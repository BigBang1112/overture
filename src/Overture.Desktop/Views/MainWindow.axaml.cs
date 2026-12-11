using System.ComponentModel;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Overture.Desktop.Views;

public sealed partial class MainWindow : Window
{
    private readonly CaptureViewModel _captures = new();
    private readonly CancellationTokenSource _shutdown = new();
    private bool _capturing;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _captures;
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        if (!Design.IsDesignMode)
        {
            _ = CaptureAsync(_shutdown.Token);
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
                _ = _shutdown.CancelAsync();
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
            await using var proxy = new ProxyProcess();
            await proxy.ReadEventsAsync(_captures.Apply, cancellationToken);
            _captures.Disconnect("Proxy stopped");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or Win32Exception or InvalidOperationException or JsonException)
        {
            _captures.Disconnect("Could not communicate with the proxy");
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
}
