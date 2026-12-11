using System.ComponentModel;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Microsoft.Extensions.Logging.Abstractions;
using Overture.Contracts;

namespace Overture.Desktop.Views;

public sealed partial class MainWindow : Window
{
    private readonly CaptureViewModel _captures = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly ILogger _logger;
    private readonly Action<string> _childDiagnostics;
    private readonly string _logFolder;
    private ProxyProcess? _proxy;
    private bool _capturing;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _captures;

        var app = Application.Current as App;
        _logger = app?.LoggerFactory.CreateLogger("Overture.Desktop") ?? NullLogger.Instance;
        _childDiagnostics = app?.ChildDiagnostics ?? (_ => { });
        _logFolder = app?.LogFolder ?? Logging.LogDirectory.Resolve();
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
            await using var proxy = new ProxyProcess(_logger, _childDiagnostics);
            _proxy = proxy;
            await proxy.ReadEventsAsync(Receive, cancellationToken);
            _captures.Disconnect("Stopped · the proxy exited");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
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
            _capturing = false;
            if (cancellationToken.IsCancellationRequested)
            {
                Dispatcher.UIThread.Post(Close);
            }
        }
    }

    private void Receive(ProxyEvent message)
    {
        switch (message)
        {
            case ProxyListening listening:
                DesktopLog.ProxyListening(_logger, listening.Port);
                break;
            case CapturesDropped dropped:
                DesktopLog.CapturesDropped(_logger, dropped.Count);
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
