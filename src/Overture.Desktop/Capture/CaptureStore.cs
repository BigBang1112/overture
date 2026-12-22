using Microsoft.Extensions.Logging.Abstractions;
using Overture.Contracts.Agents;
using Overture.Contracts.Captures;

namespace Overture.Desktop.Capture;

/// <summary>
/// Every capture of this desktop session, whatever the request list shows: the latest snapshot of each exchange,
/// which captures are shared with agents, and which were cleared. Use it on the UI thread.
/// </summary>
internal sealed class CaptureStore(ILogger? logger = null)
{
    private readonly ILogger _logger = logger ?? NullLogger.Instance;
    private readonly Dictionary<long, CapturedExchange> _byId = [];
    private readonly Dictionary<long, AgentDetail> _shared = [];

    /// <summary>IDs in capture order, oldest first.</summary>
    private readonly List<long> _order = [];

    private long _idOffset;
    private long _lastId;
    private long _clearedThrough;

    /// <summary>Raised when a new exchange is captured, with its first snapshot.</summary>
    public event EventHandler<CapturedExchange>? Added;

    /// <summary>Raised when a newer snapshot of an exchange replaces the one before.</summary>
    public event EventHandler<CapturedExchange>? Updated;

    /// <summary>Raised when captures of earlier runs of the desktop joined, all at once.</summary>
    public event EventHandler? Restored;

    /// <summary>Raised when every capture was removed.</summary>
    public event EventHandler? Cleared;

    /// <summary>Raised with the IDs of captures whose sharing with agents changed.</summary>
    public event EventHandler<IReadOnlyList<long>>? SharingChanged;

    /// <summary>Raised when the proxy reports more exchanges it couldn't pass on.</summary>
    public event EventHandler? DroppedChanged;

    /// <summary>Every capture's latest snapshot, oldest first.</summary>
    public IEnumerable<CapturedExchange> Captures => _order.Select(id => _byId[id]);

    public int Count => _order.Count;

    /// <summary>The body bytes the captures hold on disk.</summary>
    public long BodyBytes { get; private set; }

    /// <summary>Exchanges the proxy couldn't pass on because the desktop had stopped reading.</summary>
    public long Dropped { get; private set; }

    /// <summary>Adds captures of earlier runs of the desktop. Only for a store that is still empty.</summary>
    /// <param name="captures">Finished exchanges with rising ids; new ones are numbered after them.</param>
    public void Restore(IReadOnlyList<CapturedExchange> captures)
    {
        if (_lastId != 0)
        {
            throw new InvalidOperationException("Captures can only be restored before others are added.");
        }

        if (captures.Count == 0)
        {
            return;
        }

        foreach (var capture in captures)
        {
            _byId.Add(capture.Id, capture);
            _order.Add(capture.Id);
            BodyBytes += BodyBytesOf(capture);
        }

        _lastId = captures[^1].Id;
        Restored?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Prepares for a new proxy process. Each run numbers its captures from 1, so they follow the earlier ones.</summary>
    public void BeginRun()
    {
        _idOffset = _lastId;
    }

    /// <summary>Ends every exchange still in progress, since a proxy process that exited won't report on them again.</summary>
    public void EndRun()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var id in _order.ToArray())
        {
            if (!_byId.TryGetValue(id, out var capture) || capture.State != CaptureState.InProgress)
            {
                continue;
            }

            // An open tunnel or WebSocket did its job until then; a request without its whole response did not.
            var isOpenRelay = capture is { Kind: CaptureKind.Tunnel, StatusCode: 200 } or { StatusCode: 101 };
            var ended = capture with
            {
                State = isOpenRelay ? CaptureState.Completed : CaptureState.Failed,
                Failure = isOpenRelay ? null : "Overture's proxy stopped before this request finished.",
                RequestBody = Interrupted(capture.RequestBody),
                ResponseBody = Interrupted(capture.ResponseBody),
                Timings = capture.Timings with
                {
                    TotalMilliseconds = Math.Max(0, (now - capture.StartedAt).TotalMilliseconds)
                }
            };
            _byId[id] = ended;
            Updated?.Invoke(this, ended);
        }
    }

    /// <summary>Adds an exchange or replaces its snapshot. Snapshots of exchanges cleared earlier are ignored.</summary>
    /// <param name="capture">The snapshot as the current proxy run numbers it.</param>
    public void Apply(CapturedExchange capture)
    {
        var id = capture.Id + _idOffset;
        _lastId = Math.Max(_lastId, id);
        if (id <= _clearedThrough)
        {
            return;
        }

        capture = capture with { Id = id };
        if (_byId.TryGetValue(id, out var existing))
        {
            BodyBytes += BodyBytesOf(capture) - BodyBytesOf(existing);
            _byId[id] = capture;
            Updated?.Invoke(this, capture);
            return;
        }

        _byId.Add(id, capture);
        _order.Insert(PositionOf(id), id);
        BodyBytes += BodyBytesOf(capture);
        Added?.Invoke(this, capture);
    }

    public void AddDropped(long count)
    {
        Dropped += count;
        DroppedChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Finds a capture by ID, or says whether it was cleared or never existed.</summary>
    public CaptureLookup Find(long id, out CapturedExchange? capture)
    {
        if (_byId.TryGetValue(id, out capture))
        {
            return CaptureLookup.Found;
        }

        return id > 0 && id <= _clearedThrough ? CaptureLookup.Cleared : CaptureLookup.Unknown;
    }

    /// <summary>Shares captures with agents in the given detail, or stops sharing them with null.</summary>
    public void Share(IEnumerable<long> ids, AgentDetail? detail)
    {
        var changed = new List<long>();
        foreach (var id in ids)
        {
            if (!_byId.ContainsKey(id))
            {
                continue;
            }

            if (detail is { } shared)
            {
                _shared[id] = shared;
            }
            else
            {
                _shared.Remove(id);
            }

            changed.Add(id);
        }

        if (changed.Count > 0)
        {
            SharingChanged?.Invoke(this, changed);
        }
    }

    /// <summary>The detail a capture is shared in, or null when it isn't shared.</summary>
    public AgentDetail? SharedDetail(long id)
    {
        return _shared.TryGetValue(id, out var detail) ? detail : null;
    }

    /// <summary>
    /// Removes every capture and deletes their bodies. Snapshots of exchanges still in progress are ignored when they
    /// arrive.
    /// </summary>
    public void Clear()
    {
        _clearedThrough = _lastId;
        var cleared = Captures.ToArray();
        _byId.Clear();
        _order.Clear();
        _shared.Clear();
        BodyBytes = 0;
        Dropped = 0;
        Cleared?.Invoke(this, EventArgs.Empty);
        CaptureStorage.DeleteBodiesAsync(cleared).Forget(_logger);
    }

    private static CapturedBody? Interrupted(CapturedBody? body)
    {
        return body is { IsComplete: false } ? body with { IsInterrupted = true } : body;
    }

    private static long BodyBytesOf(CapturedExchange capture)
    {
        return (capture.RequestBody?.Length ?? 0) + (capture.ResponseBody?.Length ?? 0);
    }

    /// <summary>Where an ID goes to keep capture order; almost always the end.</summary>
    private int PositionOf(long id)
    {
        var index = _order.Count;
        while (index > 0 && _order[index - 1] > id)
        {
            index--;
        }

        return index;
    }
}
