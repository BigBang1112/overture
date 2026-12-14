using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Microsoft.Extensions.Logging.Abstractions;
using Overture.Contracts;
using Overture.Contracts.Agents;
using Overture.Contracts.Captures;
using Overture.Contracts.Ipc.Commands;
using Overture.Contracts.Ipc.Events;
using Overture.Desktop.Agents;
using Overture.Desktop.Capture;
using Overture.Desktop.Inspection;
using Overture.Desktop.Resend;
using Overture.Desktop.Rules;
using Overture.Desktop.Settings;
using Overture.Desktop.Sharing;
using Overture.Desktop.Throttling;
using Overture.Desktop.Updates;

namespace Overture.Desktop.Views;

public sealed partial class MainWindow : Window
{
    private readonly CaptureViewModel _captures;
    private readonly InspectionViewModel _inspection;
    private readonly RulesViewModel _rules;
    private readonly SettingsStore _settings;
    private readonly SharingSettingsViewModel _sharing;
    private readonly ThrottlingViewModel _throttling;
    private readonly AgentEndpoint _agentEndpoint;
    private readonly AgentSettingsViewModel _agentSettings;
    private readonly UpdatesViewModel _updates;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly CancellationTokenSource _agentsStop = new();
    private readonly CaptureStorage _storage = CaptureStorage.ForThisProcess();
    private readonly ILogger _logger;
    private readonly Action<string> _childDiagnostics;
    private readonly string _logFolder;
    private ProxyProcess? _proxy;
    private CancellationTokenSource? _run;
    private long _resends;
    private bool _capturing;
    private bool _restartRequested;
    private bool _confirmingClose;
    private bool _rulesSettled;
    private bool _restartToUpdate;
    private bool _systemShutdown;

    /// <summary>The state to return to from minimized: normal, maximized, or full screen.</summary>
    private WindowState _restoredState = WindowState.Normal;

    public MainWindow()
        : this(null, GitHubUpdates.ForThisCopy())
    {
    }

    /// <param name="trust">Replaces the system trust store, so tests never change it.</param>
    /// <param name="updates">Updates of this copy; null when it can't update itself, as in tests.</param>
    internal MainWindow(ICertificateTrust? trust, IAppUpdates? updates = null)
    {
        var app = Application.Current as App;
        _logger = app?.LoggerFactory.CreateLogger("Overture.Desktop") ?? NullLogger.Instance;
        _childDiagnostics = app?.ChildDiagnostics ?? (_ => { });
        _logFolder = app?.LogFolder ?? Logging.LogDirectory.Resolve();
        _settings = new SettingsStore(_logger);
        InitializeComponent();
        _inspection = new InspectionViewModel(
            _settings, trust ?? new SystemCertificateTrust(_logger), _logger, () => OpenCertificateFolderAsync().Forget(_logger));
        _sharing = new SharingSettingsViewModel(_settings);
        var activity = new AgentActivityLog();
        _captures = new CaptureViewModel(_inspection, new CaptureCommands(
            new UiCommand(() => CopyProxyAddressAsync().Forget(_logger)),
            new UiCommand(() => TestCaptureAsync().Forget(_logger)),
            new UiCommand(ToggleRecording),
            new UiCommand(ShowInspectionSettings),
            new UiCommand(ApplyPort),
            new UiCommand(() => OpenWindowsProxySettingsAsync().Forget(_logger)),
            new UiCommand(() => OpenLogFolderAsync().Forget(_logger)),
            new CopyCommands(
                new UiCommand(() => CopyCaptureAsync((capture, _) => Task.FromResult(CaptureCopy.Url(capture))).Forget(_logger)),
                new UiCommand(() => CopyCaptureAsync(CaptureCopy.RawRequestAsync).Forget(_logger)),
                new UiCommand(() => CopyCaptureAsync(CaptureCopy.RawResponseAsync).Forget(_logger)),
                new UiCommand(() => CopyCaptureAsync(CaptureCopy.CurlAsync).Forget(_logger)),
                new UiCommand(() => CopyRedactedSummaryAsync().Forget(_logger))),
            new UiCommand(() => ShareSelectedAsync().Forget(_logger)),
            new UiCommand(StopSharingSelected),
            new UiCommand(() => EditAndResendAsync().Forget(_logger)),
            new UiCommand(() => ExportHarAsync().Forget(_logger))))
        {
            Sharing = _sharing,
            Agents = _agentSettings = new AgentSettingsViewModel(_settings, activity),
            Updates = _updates = new UpdatesViewModel(_settings, updates, RestartToUpdate, _logger),
            Throttling = _throttling = new ThrottlingViewModel(_settings, ShowThrottlingSettings, _logger)
        };
        _rules = new RulesViewModel(_settings, new RulesStore(_logger), _logger);
        _captures.SearchesHeadersAndBodies = _settings.Current.SearchHeadersAndBodies;
        _captures.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CaptureViewModel.SearchesHeadersAndBodies))
            {
                var search = _captures.SearchesHeadersAndBodies;
                _settings.Update(settings => settings with { SearchHeadersAndBodies = search });
            }
        };
        var agents = new AgentService(
            _captures,
            _settings,
            _sharing.CreateRedactor,
            new AgentActions(SetRecordingForAgentAsync, ShowCapture, ShowRulesProposal),
            activity,
            _rules);
        _agentEndpoint = new AgentEndpoint(
            (request, cancellationToken) => Dispatcher.UIThread.InvokeAsync(() => request is ActivateRequest
                ? Task.FromResult<AgentReply>(BringToFront())
                : agents.HandleAsync(request, cancellationToken)),
            _logger);
        PickHarFile = PickHarFileAsync;
        DataContext = _captures;
        RulesWorkspace.DataContext = _rules;
        KeyDown += OnWindowKeyDown;
    }

    internal RulesViewModel Rules => _rules;

    /// <summary>
    /// Asks where to save a HAR file, given a suggested name, and opens it for writing; null when the user cancels.
    /// Tests replace it, since they can't answer a system file dialog.
    /// </summary>
    internal Func<string, Task<(Stream Stream, string Name)?>> PickHarFile { get; set; }

    /// <summary>Sends one request through the proxy to the built-in sample server and reports the outcome.</summary>
    internal async Task TestCaptureAsync()
    {
        if (_captures.ProxyAddress is not { } address || _captures.SamplePort is not { } samplePort)
        {
            _captures.Notice = "The proxy is not listening yet.";
            return;
        }

        _captures.Notice = "Sending a test request…";
        _captures.Notice = await TestCapture.SendAsync(
            new Uri(address), samplePort, _captures.IsRecording, _logger, _shutdown.Token);
    }

    /// <summary>Asks the proxy to pause or resume recording; forwarding continues either way.</summary>
    internal async Task SetRecordingAsync(bool isRecording)
    {
        if (_proxy is { } proxy)
        {
            await proxy.SendAsync(new SetRecording(isRecording), _shutdown.Token);
        }
    }

    /// <summary>
    /// Saves a new proxy port and restarts the proxy on it. Captures and HTTPS inspection settings carry over.
    /// Applying the same port again retries after the proxy could not listen.
    /// </summary>
    internal void ChangePort(int port)
    {
        if (!ProxyPort.IsValid(port))
        {
            _captures.PortError = "Enter a port from 1 to 65535.";
            return;
        }

        _captures.PortError = null;
        _settings.Update(settings => settings with { ProxyPort = port });
        if (!_capturing)
        {
            if (!_shutdown.IsCancellationRequested)
            {
                CaptureAsync(_shutdown.Token).Forget(_logger);
            }

            return;
        }

        if (port != _captures.Port && _run is { } run)
        {
            _restartRequested = true;
            run.Cancel();
        }
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        if (!Design.IsDesignMode)
        {
            CaptureAsync(_shutdown.Token).Forget(_logger);
            _agentEndpoint.RunAsync(_agentsStop.Token).Forget(_logger);
            _updates.RunAsync(UpdatesViewModel.FirstCheckDelay, UpdatesViewModel.CheckInterval, _shutdown.Token).Forget(_logger);
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty && change.GetNewValue<WindowState>() is var state and not WindowState.Minimized)
        {
            _restoredState = state;
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.CloseReason == WindowCloseReason.OSShutdown)
        {
            _systemShutdown = true;
        }

        // The system shutting down does not wait for an answer, so only a close the user can still cancel asks.
        if (!e.Cancel && !_rulesSettled && _rules.IsDirty && e.CloseReason != WindowCloseReason.OSShutdown)
        {
            e.Cancel = true;
            ConfirmCloseAsync().Forget(_logger);
            return;
        }

        if (_capturing && !e.Cancel)
        {
            e.Cancel = true;
            if (!_shutdown.IsCancellationRequested)
            {
                _shutdown.CancelAsync().Forget(_logger);
            }
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _agentsStop.Cancel();
        _agentsStop.Dispose();
        _shutdown.Dispose();

        // The proxy has exited by now, so no body file is still open.
        _storage.Dispose();

        // The installer replaces the app's files once this process exits. Not while the system shuts down, which may
        // stop it halfway; the update stays downloaded and installs on the next quit.
        if (!_systemShutdown)
        {
            _updates.InstallAfterExit(_restartToUpdate);
        }

        base.OnClosed(e);
    }

    /// <summary>Asks whether to save the edited rules script, then closes unless the user cancels.</summary>
    private async Task ConfirmCloseAsync()
    {
        if (_confirmingClose)
        {
            return;
        }

        _confirmingClose = true;
        try
        {
            var choice = await new UnsavedRulesDialog().ShowDialog<UnsavedRulesChoice>(this);
            if (choice == UnsavedRulesChoice.Cancel)
            {
                _restartToUpdate = false;
                return;
            }

            if (choice == UnsavedRulesChoice.Save)
            {
                await _rules.SaveAsync();

                // The window stays open on a failed save, on the workspace that says why, so the edits are not lost.
                if (_rules.IsDirty)
                {
                    _restartToUpdate = false;
                    WorkspaceTabs.SelectedItem = RulesTab;
                    return;
                }
            }

            _rulesSettled = true;
            Close();
        }
        finally
        {
            _confirmingClose = false;
        }
    }

    private async Task CaptureAsync(CancellationToken cancellationToken)
    {
        _capturing = true;
        try
        {
            do
            {
                _restartRequested = false;
                await RunProxyAsync(cancellationToken);
            }
            while (_restartRequested && !cancellationToken.IsCancellationRequested);
        }
        finally
        {
            _capturing = false;
            if (cancellationToken.IsCancellationRequested)
            {
                Dispatcher.UIThread.Post(Close);
            }
        }
    }

    /// <summary>Runs one proxy process until it exits, the window closes, or the port changes.</summary>
    private async Task RunProxyAsync(CancellationToken cancellationToken)
    {
        using var run = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _run = run;
        var port = _settings.Current.ProxyPort;
        _captures.BeginRun(port);
        try
        {
            await using var proxy = new ProxyProcess(
                _logger, _childDiagnostics, port, captureFolder: _storage.NextRunFolder());
            _proxy = proxy;
            _inspection.Connect(proxy.SendAsync, run.Token);
            _rules.Connect(proxy.SendAsync, run.Token);
            _throttling.Connect(proxy.SendAsync, run.Token);
            await proxy.ReadEventsAsync(Receive, run.Token);
            if (!run.IsCancellationRequested)
            {
                _captures.Disconnect("Stopped · the proxy exited");
            }
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or Win32Exception or InvalidOperationException or JsonException)
        {
            DesktopLog.ProxyChannelFailed(_logger, ex.GetType().FullName);
            _captures.Disconnect("Stopped · could not communicate with the proxy");
        }
        finally
        {
            _proxy = null;
            _run = null;
            _inspection.Disconnect();
            _rules.Disconnect();
            _throttling.Disconnect();
        }
    }

    private void Receive(ProxyEvent message)
    {
        switch (message)
        {
            case ProxyListening listening:
                DesktopLog.ProxyListening(_logger, listening.Port);
                break;
            case ListenFailed failed:
                DesktopLog.ProxyListenFailed(_logger, failed.Port);
                break;
            case CapturesDropped dropped:
                DesktopLog.CapturesDropped(_logger, dropped.Count);
                break;
            case InspectionChanged changed:
                _inspection.ApplyAsync(changed).Forget(_logger);
                break;
            case RulesChanged changed:
                _rules.Apply(changed);
                break;
        }

        _captures.Apply(message);
    }

    private async Task CopyProxyAddressAsync()
    {
        if (_captures.ProxyAddress is null || Clipboard is not { } clipboard)
        {
            return;
        }

        var url = $"{Uri.UriSchemeHttp}://{_captures.ProxyEndpoint}";
        await clipboard.SetTextAsync(url);
        _captures.Notice = $"Copied {url}.";
    }

    /// <summary>The selected requests, or the one in the inspector when the list reports no selection.</summary>
    private IReadOnlyList<RequestViewModel> SelectedRequests()
    {
        return _captures.SelectedRequests.Count > 0
            ? _captures.SelectedRequests
            : _captures.SelectedRequest is { } request ? [request] : [];
    }

    /// <summary>Asks how much agents may see of the selected requests, with a preview, and shares them.</summary>
    internal async Task ShareSelectedAsync()
    {
        var selected = SelectedRequests();
        if (selected.Count == 0)
        {
            return;
        }

        var target = _captures.SelectedRequest is { } inspected && selected.Contains(inspected) ? inspected : selected[0];
        var redactor = _sharing.CreateRedactor();
        var current = _settings.Current;
        var name = $"{target.Method} {target.Url}";
        var dialog = new ShareDialog(
            selected.Count,
            name.Length > 90 ? name[..89] + "…" : name,
            current.AgentAccess,
            current.AgentDetail,
            target.SharedDetail,
            async detail => (await AgentService.DescribeAsync(target.Capture, detail, redactor, _shutdown.Token)).Text,
            _logger);
        if (await dialog.ShowDialog<ShareChoice?>(this) is not { } choice)
        {
            return;
        }

        if (choice.AllowSharedAccess)
        {
            _settings.Update(settings => settings with { AgentAccess = AgentAccess.Shared });
            _agentSettings.Refresh();
        }

        _captures.Share(selected.Select(request => request.Capture.Id), choice.Detail);
        _captures.Notice = selected.Count == 1
            ? "Shared 1 request with agents."
            : $"Shared {selected.Count} requests with agents.";
    }

    private void StopSharingSelected()
    {
        var shared = SelectedRequests().Where(request => request.IsShared).ToArray();
        if (shared.Length == 0)
        {
            return;
        }

        _captures.Share(shared.Select(request => request.Capture.Id), detail: null);
        _captures.Notice = shared.Length == 1
            ? "Stopped sharing 1 request with agents."
            : $"Stopped sharing {shared.Length} requests with agents.";
    }

    /// <summary>Pauses or resumes recording for an agent; false when the proxy isn't running.</summary>
    private async Task<bool> SetRecordingForAgentAsync(bool isRecording, CancellationToken cancellationToken)
    {
        if (_proxy is not { } proxy)
        {
            return false;
        }

        await proxy.SendAsync(new SetRecording(isRecording), cancellationToken);
        return true;
    }

    /// <summary>Brings the window to the front when the user starts Overture again.</summary>
    private AgentDone BringToFront()
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = _restoredState;
        }

        Activate();
        return new AgentDone("Overture is in front.");
    }

    /// <summary>Points the user to a rules change an agent proposed, which waits in the Rules workspace.</summary>
    private void ShowRulesProposal()
    {
        if (!ReferenceEquals(WorkspaceTabs.SelectedItem, RulesTab))
        {
            _captures.Notice = "An agent proposed a rules change. Review it in the Rules tab.";
        }
    }

    /// <summary>Selects a request for an agent, in the Capture workspace.</summary>
    private void ShowCapture(long id)
    {
        WorkspaceTabs.SelectedItem = CaptureTab;
        _captures.Show(id);
    }

    /// <summary>Copies text made from the selected request and says what was copied.</summary>
    private async Task CopyCaptureAsync(Func<CapturedExchange, CancellationToken, Task<CopyText>> build)
    {
        if (_captures.SelectedRequest?.Capture is not { } capture || Clipboard is not { } clipboard)
        {
            return;
        }

        var copy = await build(capture, _shutdown.Token);
        if (copy.Text is { } text)
        {
            await clipboard.SetTextAsync(text);
        }

        _captures.Notice = copy.Notice;
    }

    /// <summary>Opens the selected request for editing and sends the result through the proxy.</summary>
    internal async Task EditAndResendAsync()
    {
        if (_captures.SelectedRequest?.Capture is not { Kind: CaptureKind.Http } capture)
        {
            return;
        }

        var draft = await ResendDraft.LoadAsync(capture, _shutdown.Token);
        if (await new ResendDialog(draft).ShowDialog<ResendEdit?>(this) is not { } edit)
        {
            return;
        }

        if (_proxy is not { CaptureFolder: { } folder } proxy)
        {
            _captures.Notice = "The proxy isn't running, so the request wasn't sent.";
            return;
        }

        var id = ++_resends;
        string? bodyFile;
        try
        {
            bodyFile = await edit.WriteBodyAsync(folder, _shutdown.Token);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            DesktopLog.ResendBodyFailed(_logger, exception.GetType().FullName);
            _captures.Notice = "Overture could not save the body to send, so the request wasn't sent.";
            return;
        }

        _captures.SelectWhenResent(id);
        await proxy.SendAsync(edit.ToCommand(id, bodyFile), _shutdown.Token);
        _captures.Notice = "Sent the request through the proxy.";
    }

    /// <summary>Redacts the selected request, shows the summary for review, and copies it unless the user cancels.</summary>
    internal async Task CopyRedactedSummaryAsync()
    {
        if (_captures.SelectedRequest?.Capture is not { } capture || Clipboard is not { } clipboard)
        {
            return;
        }

        var (summary, redacted) = await CaptureCopy.SummaryAsync(capture, _sharing.CreateRedactor(), _shutdown.Token);
        var text = await new RedactedSummaryDialog(summary, redacted.Report).ShowDialog<string?>(this);
        if (text is null)
        {
            return;
        }

        await clipboard.SetTextAsync(text);
        _captures.Notice = "Copied the redacted summary.";
    }

    /// <summary>Redacts the selected requests, shows what was redacted, and saves them as a HAR file.</summary>
    internal async Task ExportHarAsync()
    {
        var selected = SelectedRequests();
        if (selected.Count == 0)
        {
            return;
        }

        var har = await HarFile.PrepareAsync(
            selected.Select(request => request.Capture).ToArray(), _sharing.CreateRedactor(), _shutdown.Token);
        if (har.Entries.Count == 0)
        {
            _captures.Notice = "A tunnel has no HTTP messages to export as HAR.";
            return;
        }

        if (!await new HarExportDialog(har).ShowDialog<bool>(this) ||
            await PickHarFile(string.Create(CultureInfo.InvariantCulture, $"overture-{DateTime.Now:yyyy-MM-dd-HHmmss}.har"))
                is not var (stream, name))
        {
            return;
        }

        try
        {
            await using (stream)
            {
                await har.WriteAsync(stream, _shutdown.Token);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            DesktopLog.HarExportFailed(_logger, exception.GetType().FullName);
            _captures.Notice = $"Overture could not save {name}.";
            return;
        }

        var count = har.Entries.Count == 1 ? "1 request" : $"{har.Entries.Count} requests";
        _captures.Notice = $"Saved {count} to {name}.";
    }

    private async Task<(Stream Stream, string Name)?> PickHarFileAsync(string suggestedName)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export as HAR",
            SuggestedFileName = suggestedName,
            DefaultExtension = "har",
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType("HAR file") { Patterns = ["*.har"] }]
        });
        if (file is null)
        {
            return null;
        }

        using (file)
        {
            var stream = await file.OpenWriteAsync();
            if (stream.CanSeek)
            {
                // Replacing a longer file must not leave its end behind.
                stream.SetLength(0);
            }

            return (stream, file.Name);
        }
    }

    private async Task OpenWindowsProxySettingsAsync()
    {
        if (OperatingSystem.IsWindows() &&
            !await Launcher.LaunchUriAsync(new Uri("ms-settings:network-proxy")))
        {
            _captures.Notice = "Could not open Windows proxy settings. In Windows Settings, go to Network & internet → Proxy.";
        }
    }

    private async Task OpenLogFolderAsync()
    {
        Directory.CreateDirectory(_logFolder);
        if (!await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(_logFolder)))
        {
            _captures.Notice = $"Could not open the log folder. It is at {_logFolder}";
        }
    }

    private async Task OpenCertificateFolderAsync()
    {
        if (_inspection.CertificatePath is not { } path || Path.GetDirectoryName(path) is not { } folder)
        {
            return;
        }

        if (!await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(folder)))
        {
            _captures.Notice = $"Could not open the certificate folder. It is at {folder}";
        }
    }

    private void ApplyPort()
    {
        if (int.TryParse(_captures.PortText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port))
        {
            ChangePort(port);
        }
        else
        {
            _captures.PortError = "Enter a port from 1 to 65535.";
        }
    }

    private void ToggleRecording()
    {
        SetRecordingAsync(!_captures.IsRecording).Forget(_logger);
    }

    /// <summary>The command key and F (Ctrl+F, or Cmd+F on macOS) filters requests in the Capture workspace.</summary>
    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        var commandKey = Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;
        if (e.Key == Key.F && e.KeyModifiers == commandKey && WorkspaceTabs.SelectedItem == CaptureTab)
        {
            CaptureWorkspace.FocusFilter();
            e.Handled = true;
        }
    }

    /// <summary>Closes so the ready update installs and starts; unsaved rules are asked about first, as on any close.</summary>
    private void RestartToUpdate()
    {
        _restartToUpdate = true;
        Close();
    }

    private void ShowInspectionSettings()
    {
        ShowSettings(SettingsView.ScrollToInspection);
    }

    private void ShowThrottlingSettings()
    {
        ShowSettings(SettingsView.ScrollToThrottling);
    }

    private void ShowSettings(Action scroll)
    {
        WorkspaceTabs.SelectedItem = SettingsTab;
        SettingsTab.Focus();
        Dispatcher.UIThread.Post(() =>
        {
            if (WorkspaceTabs.SelectedItem == SettingsTab)
            {
                scroll();
            }
        }, DispatcherPriority.Loaded);
    }

}
