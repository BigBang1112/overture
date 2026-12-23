using System.Collections.Concurrent;
using Avalonia.Threading;
using Overture.Contracts.Captures;
using Overture.Contracts.Ipc.Events;

namespace Overture.Desktop.Proxy;

/// <summary>
/// Hands events read on a background thread to the UI thread in batches: one dispatcher job applies every event that
/// is waiting. During a burst of traffic the list then lays out and scrolls once per batch instead of once per event.
/// </summary>
/// <param name="receive">Applies one event, on the UI thread.</param>
/// <param name="cancellationToken">
/// Canceled to stop the proxy. From then on only captures are applied, since anything else is about a proxy that is
/// going away.
/// </param>
internal sealed class ProxyEventInbox(Action<ProxyEvent> receive, CancellationToken cancellationToken)
{
    private readonly ConcurrentQueue<ProxyEvent> _waiting = new();
    private int _deliveryPosted;

    /// <summary>Queues an event; called on the thread that reads the proxy's output.</summary>
    public void Add(ProxyEvent message)
    {
        _waiting.Enqueue(message);
        if (Interlocked.Exchange(ref _deliveryPosted, 1) == 0)
        {
            // Below input and rendering, which go first during a burst.
            Dispatcher.UIThread.Post(Deliver, DispatcherPriority.Background);
        }
    }

    /// <summary>Applies every waiting event, in order; called on the UI thread.</summary>
    public void Deliver()
    {
        // Cleared first, so an event queued while this runs posts another delivery rather than being missed.
        Volatile.Write(ref _deliveryPosted, 0);
        while (_waiting.TryDequeue(out var message))
        {
            if (!cancellationToken.IsCancellationRequested || message is CapturedExchange or CapturesDropped)
            {
                receive(message);
            }
        }
    }
}
