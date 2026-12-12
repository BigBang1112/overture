using System.Diagnostics;
using Microsoft.Extensions.Primitives;
using Overture.Contracts;

namespace Overture.Proxy;

/// <summary>Accumulates what the proxy learns about one exchange and publishes snapshots of it.</summary>
internal sealed class ExchangeCapture(CaptureOutbox outbox, CaptureKind kind, string method, string url)
{
    public const int BodyPreviewLimit = 64 * 1024;
    private const int MaxUrlLength = 4096;

    private readonly long _id = outbox.NextId();
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private readonly long _startedTimestamp = Stopwatch.GetTimestamp();
    private readonly string _url = url.Length <= MaxUrlLength
        ? url
        : string.Concat(url.AsSpan(0, MaxUrlLength - 1), "…");

    public BodyRecorder RequestBody { get; } = new(BodyPreviewLimit);

    public BodyRecorder ResponseBody { get; } = new(BodyPreviewLimit);

    public bool HasRequestBody { get; set; }

    public bool HasResponseBody { get; set; }

    public IReadOnlyList<CapturedHeader> RequestHeaders { get; set; } = [];

    public IReadOnlyList<CapturedHeader> ResponseHeaders { get; set; } = [];

    public int? StatusCode { get; set; }

    public string? Failure { get; set; }

    public string? TunnelReason { get; set; }

    public long? BytesSent { get; set; }

    public long? BytesReceived { get; set; }

    public TimeSpan? ConnectTime { get; set; }

    public TimeSpan? TlsTime { get; set; }

    public bool IsInspected { get; set; }

    public CapturedTls? ClientTls { get; set; }

    public CapturedTls? UpstreamTls { get; set; }

    public string? Note { get; set; }

    public bool ConnectionReused { get; set; }

    public TimeSpan? TimeToFirstByte { get; private set; }

    public TimeSpan? Download { get; private set; }

    public TimeSpan Elapsed => Stopwatch.GetElapsedTime(_startedTimestamp);

    public static IReadOnlyList<CapturedHeader> CopyHeaders(IEnumerable<KeyValuePair<string, StringValues>> headers)
    {
        var copied = new List<CapturedHeader>();
        foreach (var (name, values) in headers)
        {
            foreach (var value in values)
            {
                copied.Add(new CapturedHeader(name, HeaderEncoding.ForDisplay(value ?? string.Empty)));
            }
        }

        return copied;
    }

    public static IReadOnlyList<CapturedHeader> CopyHeaders(IEnumerable<KeyValuePair<string, IEnumerable<string>>> headers)
    {
        var copied = new List<CapturedHeader>();
        foreach (var (name, values) in headers)
        {
            foreach (var value in values)
            {
                copied.Add(new CapturedHeader(name, HeaderEncoding.ForDisplay(value)));
            }
        }

        return copied;
    }

    public void MarkFirstByte()
    {
        TimeToFirstByte = Elapsed;
    }

    public void MarkDownloaded()
    {
        if (TimeToFirstByte is { } firstByte)
        {
            Download = Elapsed - firstByte;
        }
    }

    public void Publish(CaptureState state)
    {
        outbox.Publish(new CapturedExchange
        {
            Id = _id,
            Kind = kind,
            State = state,
            StartedAt = _startedAt,
            Method = method,
            Url = _url,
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
            TunnelReason = TunnelReason,
            IsInspected = IsInspected,
            ClientTls = ClientTls,
            UpstreamTls = UpstreamTls,
            Note = Note,
            BytesSent = BytesSent,
            BytesReceived = BytesReceived
        });
    }
}
