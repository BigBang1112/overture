using System.ComponentModel;
using System.Text.Json;
using Overture.Contracts;
using Overture.Contracts.Captures;
using Overture.Contracts.Ipc.Commands;
using Overture.Contracts.Ipc.Events;
using Overture.Desktop.Capture;
using Overture.Desktop.Settings;
using Overture.Desktop.Views;

namespace Overture.Desktop.Proxy;

/// <summary>
/// Runs the proxy process for the desktop: starts it on the saved port, restarts it on a new one, sends it commands,
/// and passes what it reports to the view models that show it. Captures and settings carry over from one proxy
/// process to the next. Use it on the UI thread.
/// </summary>
/// <param name="model">The window's view models, which the proxy's events update.</param>
/// <param name="captures">Receives the proxy's captures.</param>
/// <param name="storage">Gives each proxy process a folder for captured bodies.</param>
/// <param name="childDiagnostics">Receives the proxy's structured log lines.</param>
internal sealed class ProxySession(
    MainViewModel model,
    CaptureStore captures,
    SettingsStore settings,
    CaptureStorage storage,
    ILogger logger,
    Action<string> childDiagnostics)
{
    public const string InvalidPort = "Enter a port from 1 to 65535.";

    private readonly CancellationTokenSource _stop = new();
    private Task _running = Task.CompletedTask;
    private ProxyProcess? _proxy;
    private CancellationTokenSource? _run;
    private bool _restartRequested;

    /// <summary>Whether a proxy process is running or starting, or the session is restarting it.</summary>
    public bool IsRunning => !_running.IsCompleted;

    /// <summary>The running proxy's folder for captured bodies, or null when no proxy is running.</summary>
    public string? CaptureFolder => _proxy?.CaptureFolder;

    /// <summary>Starts the proxy on the saved port, unless it is running or the session has stopped.</summary>
    public void Start()
    {
        if (IsRunning || _stop.IsCancellationRequested)
        {
            return;
        }

        _running = RunAsync(_stop.Token);
        _running.Forget(logger);
    }

    /// <summary>Stops the proxy for good and waits until it has exited.</summary>
    public async Task StopAsync()
    {
        if (!_stop.IsCancellationRequested)
        {
            await _stop.CancelAsync();
        }

        // Started by Start on this thread; a failure was logged there.
#pragma warning disable VSTHRD003
        await _running.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
#pragma warning restore VSTHRD003
    }

    /// <summary>
    /// Saves a new proxy port and restarts the proxy on it. Applying the same port again retries after the proxy could
    /// not listen.
    /// </summary>
    public void ChangePort(int port)
    {
        var status = model.Proxy;
        if (!ProxyPort.IsValid(port))
        {
            status.PortError = InvalidPort;
            return;
        }

        status.PortError = null;
        settings.Update(current => current with { ProxyPort = port });
        if (!IsRunning)
        {
            Start();
            return;
        }

        if (port != status.Port && _run is { } run)
        {
            _restartRequested = true;
            run.Cancel();
        }
    }

    /// <summary>Asks the proxy to pause or resume recording, which it confirms; false when the proxy isn't running.</summary>
    public Task<bool> SetRecordingAsync(bool isRecording, CancellationToken cancellationToken)
    {
        return SendAsync(new SetRecording(isRecording), cancellationToken);
    }

    /// <summary>Sends a command to the proxy; false when the proxy isn't running.</summary>
    public async Task<bool> SendAsync(ProxyCommand command, CancellationToken cancellationToken)
    {
        if (_proxy is not { } proxy)
        {
            return false;
        }

        await proxy.SendAsync(command, cancellationToken);
        return true;
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        do
        {
            _restartRequested = false;
            await RunProxyAsync(cancellationToken);
        }
        while (_restartRequested && !cancellationToken.IsCancellationRequested);
    }

    /// <summary>Runs one proxy process until it exits, the session stops, or the port changes.</summary>
    private async Task RunProxyAsync(CancellationToken cancellationToken)
    {
        using var run = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _run = run;
        var port = settings.Current.ProxyPort;
        captures.BeginRun();

        // A failure to listen is explained until the next try.
        if (model.Proxy.HasListenFailure)
        {
            model.Notice = null;
        }

        model.Proxy.BeginRun(port);
        try
        {
            await using var proxy = new ProxyProcess(
                logger, childDiagnostics, port, captureFolder: storage.NextRunFolder());
            _proxy = proxy;
            model.Inspection.Connect(proxy.SendAsync, run.Token);
            model.Rules.Connect(proxy.SendAsync, run.Token);
            model.Throttling.Connect(proxy.SendAsync, run.Token);
            await proxy.ReadEventsAsync(Receive, run.Token);
            if (!run.IsCancellationRequested)
            {
                model.Proxy.Disconnect("Stopped · the proxy exited");
            }
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or Win32Exception or InvalidOperationException or JsonException)
        {
            DesktopLog.ProxyChannelFailed(logger, ex.GetType().FullName);
            model.Proxy.Disconnect("Stopped · could not communicate with the proxy");
        }
        finally
        {
            _proxy = null;
            _run = null;
            model.Inspection.Disconnect();
            model.Rules.Disconnect();
            model.Throttling.Disconnect();
        }
    }

    private void Receive(ProxyEvent message)
    {
        switch (message)
        {
            case CapturedExchange capture:
                captures.Apply(capture);
                break;
            case ProxyListening listening:
                DesktopLog.ProxyListening(logger, listening.Port);
                break;
            case ListenFailed failed:
                DesktopLog.ProxyListenFailed(logger, failed.Port);
                model.Notice = failed.Reason;
                break;
            case CapturesDropped dropped:
                DesktopLog.CapturesDropped(logger, dropped.Count);
                captures.AddDropped(dropped.Count);
                break;
            case InspectionChanged changed:
                model.Inspection.ApplyAsync(changed).Forget(logger);
                break;
            case RulesChanged changed:
                model.Rules.Apply(changed);
                break;
        }

        model.Proxy.Apply(message);
    }
}
