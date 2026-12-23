using Overture.Contracts.Ipc.Events;
using Overture.Contracts.Rules;

namespace Overture.Contracts.Captures;

/// <summary>
/// The latest known state of one proxied exchange. The proxy may send several snapshots with the same
/// <see cref="Id"/> as the exchange progresses; each replaces the previous one.
/// </summary>
public sealed record CapturedExchange : ProxyEvent
{
    /// <summary>The <see cref="Failure"/> of an exchange that the proxy stopping cut short.</summary>
    public const string ProxyStoppedFailure = "Overture's proxy stopped before this request finished.";

    public required long Id { get; init; }

    public required CaptureKind Kind { get; init; }

    public required CaptureState State { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    public required string Method { get; init; }

    /// <summary>The absolute URL for HTTP exchanges, or the host and port for tunnels.</summary>
    public required string Url { get; init; }

    /// <summary>The socket owner, when the platform could identify it.</summary>
    public CapturedClientProcess? ClientProcess { get; init; }

    /// <summary>For a request the desktop asked the proxy to send, the id it gave in that command.</summary>
    public long? ResendId { get; init; }

    public int? StatusCode { get; init; }

    public IReadOnlyList<CapturedHeader> RequestHeaders { get; init; } = [];

    public IReadOnlyList<CapturedHeader> ResponseHeaders { get; init; } = [];

    public CapturedBody? RequestBody { get; init; }

    public CapturedBody? ResponseBody { get; init; }

    public CaptureTimings Timings { get; init; } = new();

    /// <summary>Why the exchange failed, in words suitable for the inspector.</summary>
    public string? Failure { get; init; }

    /// <summary>What ended a failed exchange, or null for failures of any other kind.</summary>
    public FailureKind? FailureKind { get; init; }

    /// <summary>Why a connection was relayed without decryption.</summary>
    public string? TunnelReason { get; init; }

    /// <summary>Whether HTTPS inspection decrypted this exchange or tunnel.</summary>
    public bool IsInspected { get; init; }

    /// <summary>TLS between the client and Overture, for inspected HTTPS.</summary>
    public CapturedTls? ClientTls { get; init; }

    /// <summary>TLS between Overture and the server, for inspected HTTPS.</summary>
    public CapturedTls? UpstreamTls { get; init; }

    /// <summary>What the request rule did, when rules ran for this exchange.</summary>
    public CapturedRuleRun? RequestRule { get; init; }

    /// <summary>What the response rule did, when rules ran for this exchange.</summary>
    public CapturedRuleRun? ResponseRule { get; init; }

    /// <summary>The simulated slow network the exchange went through, if throttling slowed it.</summary>
    public CapturedThrottle? Throttle { get; init; }

    /// <summary>Anything else the inspector should say about this capture.</summary>
    public string? Note { get; init; }

    public long? BytesSent { get; init; }

    public long? BytesReceived { get; init; }

    /// <summary>
    /// Whether headers, and if that wasn't enough the rule runs, were left out because the snapshot exceeded the IPC
    /// frame limit.
    /// </summary>
    public bool DetailsOmitted { get; init; }
}
