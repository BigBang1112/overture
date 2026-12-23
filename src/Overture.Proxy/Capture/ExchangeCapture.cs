using System.Diagnostics;
using Overture.Contracts.Captures;
using Overture.Contracts.Rules;

namespace Overture.Proxy.Capture;

/// <summary>Accumulates what the proxy learns about one exchange and publishes snapshots of it.</summary>
internal sealed class ExchangeCapture(
    CaptureOutbox outbox, CaptureKind kind, string method, string url, CapturedClientProcess? clientProcess)
{
    private readonly long _id = outbox.NextId();
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private readonly long _startedTimestamp = Stopwatch.GetTimestamp();
    private long _clientLeftTicks;

    public BodyRecorder RequestBody => field ??= new BodyRecorder(outbox.BodyFile(_id, "request"));

    public BodyRecorder ResponseBody => field ??= new BodyRecorder(outbox.BodyFile(_id, "response"));

    public bool HasRequestBody { get; set; }

    public bool HasResponseBody { get; set; }

    public IReadOnlyList<CapturedHeader> RequestHeaders { get; set; } = [];

    public IReadOnlyList<CapturedHeader> ResponseHeaders { get; set; } = [];

    public int? StatusCode { get; set; }

    public string? Failure { get; set; }

    public FailureKind? FailureKind { get; set; }

    public string? TunnelReason { get; set; }

    public long? BytesSent { get; set; }

    public long? BytesReceived { get; set; }

    public TimeSpan? ConnectTime { get; set; }

    public TimeSpan? TlsTime { get; set; }

    public bool IsInspected { get; set; }

    public long? ResendId { get; set; }

    public CapturedTls? ClientTls { get; set; }

    public CapturedTls? UpstreamTls { get; set; }

    public string? Note { get; set; }

    public CapturedRuleRun? RequestRule { get; set; }

    public CapturedRuleRun? ResponseRule { get; set; }

    public bool ConnectionReused { get; set; }

    public CapturedThrottle? Throttle { get; set; }

    public TimeSpan? TimeToFirstByte { get; private set; }

    public TimeSpan? Download { get; private set; }

    public TimeSpan Elapsed => Stopwatch.GetElapsedTime(_startedTimestamp);

    /// <summary>When the client was first seen to have closed its side of the connection, if it has.</summary>
    public TimeSpan? ClientLeft => Interlocked.Read(ref _clientLeftTicks) is > 0 and var ticks ? new TimeSpan(ticks) : null;

    /// <summary>Notes that the client closed its side of the connection. Only the first call counts.</summary>
    /// <param name="at">When the client closed it, as time since the exchange started; by default now.</param>
    public void MarkClientLeft(TimeSpan? at = null)
    {
        Interlocked.CompareExchange(ref _clientLeftTicks, (at ?? Elapsed).Ticks, 0);
    }

    public void MarkFirstByte()
    {
        TimeToFirstByte = Elapsed;
    }

    public void MarkDownloaded()
    {
        var firstByte = TimeToFirstByte;
        if (firstByte is not null)
        {
            Download = Elapsed - firstByte.Value;
        }
    }

    public void Publish(CaptureState state)
    {
        if (state != CaptureState.InProgress)
        {
            // The exchange is over: close the body files so the desktop can remove them later.
            RequestBody.Close();
            ResponseBody.Close();
        }

        outbox.Publish(new CapturedExchange
        {
            Id = _id,
            Kind = kind,
            State = state,
            StartedAt = _startedAt,
            Method = method,
            Url = url,
            ClientProcess = clientProcess,
            ResendId = ResendId,
            StatusCode = StatusCode,
            RequestHeaders = RequestHeaders,
            ResponseHeaders = ResponseHeaders,
            RequestBody = HasRequestBody ? RequestBody.Snapshot() : null,
            ResponseBody = HasResponseBody ? ResponseBody.Snapshot() : null,
            Timings = new CaptureTimings
            {
                ConnectMilliseconds = ConnectTime?.TotalMilliseconds,
                TlsHandshakeMilliseconds = TlsTime?.TotalMilliseconds,
                ConnectionReused = ConnectionReused,
                TimeToFirstByteMilliseconds = TimeToFirstByte?.TotalMilliseconds,
                DownloadMilliseconds = Download?.TotalMilliseconds,
                TotalMilliseconds = state == CaptureState.InProgress ? null : Elapsed.TotalMilliseconds
            },
            Failure = Failure,
            FailureKind = FailureKind,
            TunnelReason = TunnelReason,
            IsInspected = IsInspected,
            ClientTls = ClientTls,
            UpstreamTls = UpstreamTls,
            RequestRule = RequestRule,
            ResponseRule = ResponseRule,
            Throttle = Throttle,
            Note = Note,
            BytesSent = BytesSent,
            BytesReceived = BytesReceived
        });
    }
}
