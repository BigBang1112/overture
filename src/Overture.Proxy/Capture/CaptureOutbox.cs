using System.Diagnostics.CodeAnalysis;
using System.Threading.Channels;
using Overture.Contracts.Captures;
using Overture.Contracts.Ipc.Events;

namespace Overture.Proxy.Capture;

/// <summary>
/// Collects events for the desktop. Captures are coalesced by id so that a slow reader receives each exchange's
/// latest state instead of a backlog of stale snapshots, and publishing never waits for the reader. Bodies stay in
/// files under <paramref name="captureFolder"/>, so pending snapshots are small.
/// </summary>
internal sealed class CaptureOutbox(string captureFolder)
{
    /// <summary>
    /// Snapshots carry no bodies, so a backlog this long only builds up if the desktop stops reading; then the
    /// newest exchanges are counted as dropped rather than growing memory without bound.
    /// </summary>
    private const int MaxPendingCaptures = 50_000;
    private readonly Lock _gate = new();
    private readonly Dictionary<long, CapturedExchange> _pending = [];
    private readonly Queue<long> _order = new();
    private readonly Queue<ProxyEvent> _control = new();
    private readonly Channel<bool> _signal = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropWrite,
            SingleReader = true
        });

    private long _nextId;
    private long _dropped;
    private volatile bool _isRecording = true;

    public bool IsRecording => _isRecording;

    /// <summary>The file for one side of an exchange's body.</summary>
    public string BodyFile(long id, string side)
    {
        return Path.Combine(captureFolder, $"{id}-{side}.body");
    }

    public long NextId()
    {
        return Interlocked.Increment(ref _nextId);
    }

    public void SetRecording(bool isRecording)
    {
        _isRecording = isRecording;
        Enqueue(new RecordingChanged(isRecording));
    }

    public void Enqueue(ProxyEvent message)
    {
        lock (_gate)
        {
            _control.Enqueue(message);
        }

        _signal.Writer.TryWrite(true);
    }

    public void Publish(CapturedExchange capture)
    {
        lock (_gate)
        {
            if (_pending.ContainsKey(capture.Id))
            {
                _pending[capture.Id] = capture;
            }
            else if (_pending.Count >= MaxPendingCaptures)
            {
                _dropped++;
            }
            else
            {
                _pending.Add(capture.Id, capture);
                _order.Enqueue(capture.Id);
            }
        }

        _signal.Writer.TryWrite(true);
    }

    /// <summary>Ends <see cref="ReadAllAsync"/> once it has returned every event so far.</summary>
    public void Complete()
    {
        _signal.Writer.TryComplete();
    }

    public async IAsyncEnumerable<ProxyEvent> ReadAllAsync()
    {
        while (await _signal.Reader.WaitToReadAsync())
        {
            _signal.Reader.TryRead(out _);
            while (TryTake(out var message))
            {
                yield return message;
            }
        }
    }

    private bool TryTake([NotNullWhen(true)] out ProxyEvent? message)
    {
        lock (_gate)
        {
            if (_dropped > 0)
            {
                message = new CapturesDropped(_dropped);
                _dropped = 0;
                return true;
            }

            if (_control.TryDequeue(out var control))
            {
                message = control;
                return true;
            }

            while (_order.TryDequeue(out var id))
            {
                if (_pending.Remove(id, out var capture))
                {
                    message = capture;
                    return true;
                }
            }
        }

        message = null;
        return false;
    }
}
