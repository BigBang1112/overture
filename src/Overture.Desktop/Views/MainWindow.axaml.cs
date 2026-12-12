using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Microsoft.Extensions.Logging.Abstractions;
using Overture.Contracts;
using Overture.Contracts.Ipc.Commands;
using Overture.Contracts.Ipc.Events;
using Overture.Desktop.Capture;
using Overture.Desktop.Inspection;
using Overture.Desktop.Settings;

namespace Overture.Desktop.Views;

public sealed partial class MainWindow : Window
{
    private readonly CaptureViewModel _captures;
    private readonly InspectionViewModel _inspection;
    private readonly SettingsStore _settings;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly ILogger _logger;
    private readonly Action<string> _childDiagnostics;
    private readonly string _logFolder;
    private ProxyProcess? _proxy;
    private CancellationTokenSource? _run;
    private bool _capturing;
    private bool _restartRequested;

    public MainWindow()
        : this(null)
    {
    }

    /// <param name="trust">Replaces the system trust store, so tests never change it.</param>
    internal MainWindow(ICertificateTrust? trust)
    {
        var app = Application.Current as App;
        _logger = app?.LoggerFactory.CreateLogger("Overture.Desktop") ?? NullLogger.Instance;
        _childDiagnostics = app?.ChildDiagnostics ?? (_ => { });
        _logFolder = app?.LogFolder ?? Logging.LogDirectory.Resolve();
        _settings = new SettingsStore(_logger);
        _inspection = new InspectionViewModel(_settings, trust ?? new SystemCertificateTrust(_logger), _logger);
        _captures = new CaptureViewModel(_inspection);

        InitializeComponent();
        DataContext = _captures;
    }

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
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);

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
        _shutdown.Dispose();
        base.OnClosed(e);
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
            await using var proxy = new ProxyProcess(_logger, _childDiagnostics, port);
            _proxy = proxy;
            _inspection.Connect(proxy.SendAsync, run.Token);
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
        }

        _captures.Apply(message);
    }

    private async Task CopyProxyAddressAsync()
    {
        if (_captures.ProxyAddress is not { } address || Clipboard is not { } clipboard)
        {
            return;
        }

        await clipboard.SetTextAsync(address);
        _captures.Notice = $"Copied {address}. Use it as the HTTP and HTTPS proxy in your client.";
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

    private void OnApplyPortClick(object? sender, RoutedEventArgs e)
    {
        if (int.TryParse(_captures.PortText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port))
        {
            ChangePort(port);
            if (_captures.PortError is null)
            {
                PortButton.Flyout?.Hide();
            }
        }
        else
        {
            _captures.PortError = "Enter a port from 1 to 65535.";
        }
    }

    private void OnInspectionPanelClick(object? sender, RoutedEventArgs e)
    {
        _inspection.IsPanelOpen = !_inspection.IsPanelOpen;
    }

    private void OnSetUpInspectionClick(object? sender, RoutedEventArgs e)
    {
        _inspection.SetUpAsync().Forget(_logger);
    }

    private void OnDismissInspectionClick(object? sender, RoutedEventArgs e)
    {
        _inspection.DismissSetup();
    }

    private void OnToggleInspectionClick(object? sender, RoutedEventArgs e)
    {
        _inspection.SetEnabledAsync(!_inspection.IsEnabled).Forget(_logger);
    }

    private void OnTrustCertificateClick(object? sender, RoutedEventArgs e)
    {
        _inspection.TrustAsync().Forget(_logger);
    }

    private void OnCheckTrustClick(object? sender, RoutedEventArgs e)
    {
        _inspection.CheckTrustAsync().Forget(_logger);
    }

    private void OnSaveExclusionsClick(object? sender, RoutedEventArgs e)
    {
        _inspection.SaveExclusionsAsync().Forget(_logger);
    }

    private void OnOpenCertificateFolderClick(object? sender, RoutedEventArgs e)
    {
        OpenCertificateFolderAsync().Forget(_logger);
    }

    private void OnRemoveCertificateClick(object? sender, RoutedEventArgs e)
    {
        _inspection.RemoveAsync().Forget(_logger);
    }

    private void OnCopyProxyAddressClick(object? sender, RoutedEventArgs e)
    {
        CopyProxyAddressAsync().Forget(_logger);
    }

    private void OnTestCaptureClick(object? sender, RoutedEventArgs e)
    {
        TestCaptureAsync().Forget(_logger);
    }

    private void OnToggleRecordingClick(object? sender, RoutedEventArgs e)
    {
        SetRecordingAsync(!_captures.IsRecording).Forget(_logger);
    }

    private void OnOpenLogFolderClick(object? sender, RoutedEventArgs e)
    {
        OpenLogFolderAsync().Forget(_logger);
    }
}
