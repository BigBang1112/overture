using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Microsoft.Extensions.Logging.Abstractions;
using Overture.Contracts;
using Overture.Contracts.Agents;
using Overture.Contracts.Ipc.Commands;
using Overture.Desktop.Agents;
using Overture.Desktop.Capture;
using Overture.Desktop.Inspection;
using Overture.Desktop.Proxy;
using Overture.Desktop.Rules;
using Overture.Desktop.Settings;
using Overture.Desktop.Sharing;
using Overture.Desktop.Throttling;
using Overture.Desktop.Updates;

namespace Overture.Desktop.Views;

/// <summary>
/// The main window. It puts the app together, and handles what belongs to the window itself: switching workspaces,
/// coming to the front, and closing once unsaved rules are settled and the proxy has stopped.
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly CancellationTokenSource _shutdown = new();
    private readonly CancellationTokenSource _agentsStop = new();
    private readonly CaptureHistory _history;
    private readonly AgentEndpoint _agentEndpoint;
    private readonly ILogger _logger;
    private readonly string _logFolder;
    private bool _confirmingClose;
    private bool _rulesSettled;
    private bool _restartToUpdate;
    private bool _systemShutdown;

    /// <summary>The state to return to from minimized: normal, maximized, or full screen.</summary>
    private WindowState _restoredState = WindowState.Normal;

    /// <summary>For the XAML previewer; the app passes its data folder to the other constructor.</summary>
    public MainWindow()
        : this(DataFolder.FromEnvironment())
    {
    }

    /// <param name="data">Where the window keeps settings, rules, and captured bodies.</param>
    /// <param name="trust">Replaces the system trust store, so tests never change it.</param>
    /// <param name="updates">Updates of this copy; null when it can't update itself, as in tests.</param>
    internal MainWindow(DataFolder data, ICertificateTrust? trust = null, IAppUpdates? updates = null)
    {
        var app = Application.Current as App;
        _logger = app?.LoggerFactory.CreateLogger("Overture.Desktop") ?? NullLogger.Instance;
        _logFolder = app?.LogFolder ?? Logging.LogDirectory.Resolve();
        var settings = new SettingsStore(_logger, data.Settings);
        // Settings that can't be read don't say that the user wants kept captures gone.
        var storage = CaptureStorage.ForThisProcess(
            data.Captures, keepSaved: settings.Current.KeepCaptures || settings.LoadFailed);
        InitializeComponent();

        Connection = new ProxyConnection(_logger);
        var store = new CaptureStore(_logger);
        var proxy = new ProxyStatusViewModel(Connection);
        var activity = new AgentActivityLog();
        var captures = new CaptureViewModel(store, proxy, _logger)
        {
            SearchesHeadersAndBodies = settings.Current.SearchHeadersAndBodies,
            OutlivesApp = settings.Current.KeepCaptures
        };
        settings.Changed += (_, _) => captures.OutlivesApp = settings.Current.KeepCaptures;
        captures.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CaptureViewModel.SearchesHeadersAndBodies))
            {
                var search = captures.SearchesHeadersAndBodies;
                settings.Update(current => current with { SearchHeadersAndBodies = search });
            }
        };
        Model = new MainViewModel(
            captures,
            proxy,
            new InspectionViewModel(
                settings, trust ?? new SystemCertificateTrust(_logger), Connection, _logger,
                () => OpenCertificateFolderAsync().Forget(_logger)),
            new RulesViewModel(settings, new RulesStore(_logger, data.RulesScript), Connection, _logger),
            new ThrottlingViewModel(settings, Connection, ShowThrottlingSettings, _logger),
            new CaptureHistoryViewModel(settings),
            new SharingSettingsViewModel(settings),
            new AgentSettingsViewModel(settings, activity),
            new UpdatesViewModel(settings, updates, RestartToUpdate, _logger))
        {
            ShowInspectionSettings = new UiCommand(ShowInspectionSettings),
            OpenLogFolder = new UiCommand(() => OpenLogFolderAsync().Forget(_logger))
        };

        _history = new CaptureHistory(store, storage, settings, _logger, notice => Model.Notice = notice);
        Session = new ProxySession(
            Model, Connection, store, settings, storage, data, _logger, app?.ChildDiagnostics ?? (_ => { }))
        {
            Prepare = _history.RestoreAsync
        };
        ProxyActions = new ProxyActions(this, Model, Session, Connection, _logger, _shutdown.Token);
        CaptureActions = new CaptureActions(this, Model, store, settings, Session, Connection, _logger, _shutdown.Token);
        proxy.Commands = ProxyActions.Commands;
        captures.Commands = CaptureActions.Commands;

        var agents = new AgentService(
            store,
            proxy,
            Model.Inspection,
            Model.Throttling,
            Model.Rules,
            settings,
            Model.Sharing.CreateRedactor,
            new AgentActions(
                (isRecording, cancellationToken) => Connection.SendAsync(new SetRecording(isRecording), cancellationToken),
                ShowCapture,
                ShowRulesProposal),
            activity);
        _agentEndpoint = new AgentEndpoint(
            AgentPipe.NameFor(data),
            (request, cancellationToken) => Dispatcher.UIThread.InvokeAsync(() => request is ActivateRequest
                ? Task.FromResult<AgentReply>(BringToFront())
                : agents.HandleAsync(request, cancellationToken)),
            _logger);
        DataContext = Model;
        KeyDown += OnWindowKeyDown;
    }

    internal MainViewModel Model { get; }

    internal ProxyConnection Connection { get; }

    internal ProxySession Session { get; }

    internal ProxyActions ProxyActions { get; }

    internal CaptureActions CaptureActions { get; }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        if (!Design.IsDesignMode)
        {
            Session.Start();
            _agentEndpoint.RunAsync(_agentsStop.Token).Forget(_logger);
            Model.Updates.RunAsync(UpdatesViewModel.FirstCheckDelay, UpdatesViewModel.CheckInterval, _shutdown.Token).Forget(_logger);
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
        if (!e.Cancel && !_rulesSettled && Model.Rules.IsDirty && e.CloseReason != WindowCloseReason.OSShutdown)
        {
            e.Cancel = true;
            ConfirmCloseAsync().Forget(_logger);
            return;
        }

        // The window closes once the proxy has exited, so no body file is still open when captures are kept or deleted.
        if (Session.IsRunning && !e.Cancel)
        {
            e.Cancel = true;
            if (!_shutdown.IsCancellationRequested)
            {
                CloseWhenStoppedAsync().Forget(_logger);
            }
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _agentsStop.Cancel();
        _agentsStop.Dispose();
        _shutdown.Dispose();

        // The proxy has exited by now, so no body file is still open.
        _history.Close();

        // The installer replaces the app's files once this process exits. Not while the system shuts down, which may
        // stop it halfway; the update stays downloaded and installs on the next quit.
        if (!_systemShutdown)
        {
            Model.Updates.InstallAfterExit(_restartToUpdate);
        }

        base.OnClosed(e);
    }

    /// <summary>Cancels what the window's actions are doing, stops the proxy, and closes.</summary>
    private async Task CloseWhenStoppedAsync()
    {
        await _shutdown.CancelAsync();
        await Session.StopAsync();
        Close();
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
                await Model.Rules.SaveAsync();

                // The window stays open on a failed save, on the workspace that says why, so the edits are not lost.
                if (Model.Rules.IsDirty)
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
            Model.Notice = "An agent proposed a rules change. Review it in the Rules tab.";
        }
    }

    /// <summary>Selects a request for an agent, in the Capture workspace.</summary>
    private void ShowCapture(long id)
    {
        WorkspaceTabs.SelectedItem = CaptureTab;
        Model.Captures.Show(id);
    }

    private async Task OpenLogFolderAsync()
    {
        Directory.CreateDirectory(_logFolder);
        if (!await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(_logFolder)))
        {
            Model.Notice = $"Could not open the log folder. It is at {_logFolder}";
        }
    }

    private async Task OpenCertificateFolderAsync()
    {
        if (Model.Inspection.CertificatePath is not { } path || Path.GetDirectoryName(path) is not { } folder)
        {
            return;
        }

        if (!await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(folder)))
        {
            Model.Notice = $"Could not open the certificate folder. It is at {folder}";
        }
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
