using System.ComponentModel;
using System.Text.Json;
using Overture.Contracts;
using Overture.Contracts.Captures;
using Overture.Contracts.Ipc.Events;
using Overture.Desktop.Capture;
using Overture.Desktop.Settings;
using Overture.Desktop.Views;

namespace Overture.Desktop.Proxy;

/// <summary>
/// Runs the proxy process for the desktop: starts it on the saved port, restarts it on a new one, and attaches each
/// process to the <see cref="ProxyConnection"/> that view models use. Captures and settings carry over from one proxy
/// process to the next. Use it on the UI thread.
/// </summary>
internal sealed class ProxySession
{
    public const string InvalidPort = "Enter a port from 1 to 65535.";

    private readonly MainViewModel _model;
    private readonly ProxyConnection _connection;
    private readonly SettingsStore _settings;
    private readonly CaptureStore _captures;
    private readonly CaptureStorage _storage;
    private readonly DataFolder _data;
    private readonly ILogger _logger;
    private readonly Action<string> _childDiagnostics;
    private readonly CancellationTokenSource _stop = new();
    private Task _running = Task.CompletedTask;
    private ProxyProcess? _proxy;
    private CancellationTokenSource? _run;
    private bool _restartRequested;
    private bool _prepared;

    /// <param name="model">The window's view models, which show the proxy's status.</param>
    /// <param name="connection">Each proxy process is attached to it while it runs.</param>
    /// <param name="captures">Receives the proxy's captures.</param>
    /// <param name="storage">Gives each proxy process a folder for captured bodies.</param>
    /// <param name="data">The data folder each proxy process shares with the desktop.</param>
    /// <param name="childDiagnostics">Receives the proxy's structured log lines.</param>
    public ProxySession(
        MainViewModel model,
        ProxyConnection connection,
        CaptureStore captures,
        SettingsStore settings,
        CaptureStorage storage,
        DataFolder data,
        ILogger logger,
        Action<string> childDiagnostics)
    {
        _model = model;
        _connection = connection;
        _captures = captures;
        _settings = settings;
        _storage = storage;
        _data = data;
        _logger = logger;
        _childDiagnostics = childDiagnostics;
        connection.On<CapturedExchange>(captures.Apply);
        connection.On<CapturesDropped>(dropped =>
        {
            DesktopLog.CapturesDropped(logger, dropped.Count);
            captures.AddDropped(dropped.Count);
        });
        connection.On<ProxyListening>(listening => DesktopLog.ProxyListening(logger, listening.Port));
        connection.On<ListenFailed>(failed =>
        {
            DesktopLog.ProxyListenFailed(logger, failed.Port);
            model.Notice = failed.Reason;
        });
    }

    /// <summary>What to finish before the first proxy process starts, such as restoring earlier captures.</summary>
    public Func<CancellationToken, Task>? Prepare { get; init; }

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
        _running.Forget(_logger);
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
        var status = _model.Proxy;
        if (!ProxyPort.IsValid(port))
        {
            status.PortError = InvalidPort;
            return;
        }

        status.PortError = null;
        _settings.Update(current => current with { ProxyPort = port });
        if (!IsRunning)
        {
            Start();
            return;
        }

        if (port != status.Port && _run is not null)
        {
            _restartRequested = true;
            _run.Cancel();
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        if (!_prepared && Prepare is not null)
        {
            _prepared = true;
            await Prepare(cancellationToken);
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }
        }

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
        var port = _settings.Current.ProxyPort;
        _captures.BeginRun();

        // A failure to listen is explained until the next try.
        if (_model.Proxy.HasListenFailure)
        {
            _model.Notice = null;
        }

        _model.Proxy.BeginRun(port);
        try
        {
            await using var proxy = new ProxyProcess(
                _logger, _childDiagnostics, port, _data, _storage.NextRunFolder());
            _proxy = proxy;
            _connection.Attach(proxy.SendAsync, run.Token);
            var inbox = new ProxyEventInbox(_connection.Receive, run.Token);
            try
            {
                // Reading and decoding stay off the UI thread, which applies what arrived in batches.
                await Task.Run(() => proxy.ReadEventsAsync(inbox.Add, run.Token), CancellationToken.None);
            }
            finally
            {
                inbox.Deliver();
            }

            if (!run.IsCancellationRequested)
            {
                _model.Proxy.ShowStopped("Stopped · the proxy exited");
            }
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or Win32Exception or InvalidOperationException or JsonException)
        {
            DesktopLog.ProxyChannelFailed(_logger, ex.GetType().FullName);
            _model.Proxy.ShowStopped("Stopped · could not communicate with the proxy");
        }
        finally
        {
            _proxy = null;
            _run = null;
            _connection.Detach();
            _captures.EndRun();
        }
    }
}
