using Microsoft.Extensions.Logging.Abstractions;
using Overture.Contracts.Ipc.Commands;
using Overture.Contracts.Ipc.Events;

namespace Overture.Desktop.Proxy;

/// <summary>
/// The desktop's channel to the proxy, which stays the same while proxy processes come and go. View models send
/// commands through it, subscribe to the events they show, and resend their settings when a new proxy connects.
/// <see cref="ProxySession"/> attaches each proxy process and detaches it when it stops. Use it on the UI thread.
/// </summary>
internal sealed class ProxyConnection(ILogger? logger = null)
{
    private readonly ILogger _logger = logger ?? NullLogger.Instance;
    private readonly Dictionary<Type, List<Action<ProxyEvent>>> _handlers = [];
    private Func<ProxyCommand, CancellationToken, Task>? _send;

    /// <summary>Raised when a proxy process is attached, so view models can send it their settings.</summary>
    public event EventHandler? Connected;

    /// <summary>Raised when the attached proxy process stopped.</summary>
    public event EventHandler? Disconnected;

    public bool IsConnected => _send is not null;

    /// <summary>
    /// Canceled when the attached proxy stops, for a restart or for good; it tells one proxy run from the next.
    /// <see cref="CancellationToken.None"/> while no proxy is attached.
    /// </summary>
    public CancellationToken Lifetime { get; private set; }

    /// <summary>Calls <paramref name="handle"/> with every event of type <typeparamref name="TEvent"/> the proxy sends.</summary>
    public void On<TEvent>(Action<TEvent> handle)
        where TEvent : ProxyEvent
    {
        if (!_handlers.TryGetValue(typeof(TEvent), out var handlers))
        {
            handlers = [];
            _handlers.Add(typeof(TEvent), handlers);
        }

        handlers.Add(message => handle((TEvent)message));
    }

    /// <summary>
    /// Sends a command to the attached proxy. Returns false when no proxy is attached or the channel to it failed,
    /// which <see cref="Disconnected"/> soon follows.
    /// </summary>
    /// <param name="cancellationToken">Cancels the send, as stopping the proxy does too.</param>
    public async Task<bool> SendAsync(ProxyCommand command, CancellationToken cancellationToken = default)
    {
        var send = _send;
        if (send is null)
        {
            return false;
        }

        var lifetime = Lifetime;
        try
        {
            using var linked = cancellationToken.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(lifetime, cancellationToken)
                : null;
            await send(command, linked?.Token ?? lifetime);
            return true;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested || cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or InvalidOperationException)
        {
            DesktopLog.ProxyChannelFailed(_logger, exception.GetType().FullName);
            return false;
        }
    }

    /// <summary>Starts sending to a newly started proxy and raises <see cref="Connected"/>.</summary>
    /// <param name="lifetime">Canceled when the proxy stops.</param>
    public void Attach(Func<ProxyCommand, CancellationToken, Task> send, CancellationToken lifetime)
    {
        _send = send;
        Lifetime = lifetime;
        Connected?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Stops sending to the proxy, which has stopped, and raises <see cref="Disconnected"/>.</summary>
    public void Detach()
    {
        if (_send is null)
        {
            return;
        }

        _send = null;
        Lifetime = default;
        Disconnected?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Passes an event from the proxy to the subscribers of its type.</summary>
    public void Receive(ProxyEvent message)
    {
        if (_handlers.TryGetValue(message.GetType(), out var handlers))
        {
            foreach (var handle in handlers)
            {
                handle(message);
            }
        }
    }
}
