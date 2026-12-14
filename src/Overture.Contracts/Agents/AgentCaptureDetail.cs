using Overture.Contracts.Captures;

namespace Overture.Contracts.Agents;

/// <summary>One capture in as much detail as it is shared, with secrets redacted.</summary>
public sealed record AgentCaptureDetail
{
    public required AgentCapture Summary { get; init; }

    public CaptureTimings Timings { get; init; } = new();

    public string? Failure { get; init; }

    public string? TunnelReason { get; init; }

    /// <summary>The request headers; null when the detail level leaves them out.</summary>
    public IReadOnlyList<CapturedHeader>? RequestHeaders { get; init; }

    public IReadOnlyList<CapturedHeader>? ResponseHeaders { get; init; }

    /// <summary>The request body; null when the detail level leaves bodies out or there is no body.</summary>
    public AgentBody? RequestBody { get; init; }

    public AgentBody? ResponseBody { get; init; }

    /// <summary>What the request rule did; null when no rule ran or the detail level leaves headers out.</summary>
    public AgentRuleRun? RequestRule { get; init; }

    /// <summary>What the response rule did; null when no rule ran or the detail level leaves headers out.</summary>
    public AgentRuleRun? ResponseRule { get; init; }

    /// <summary>The simulated slow network that slowed this request down, if any.</summary>
    public CapturedThrottle? Throttle { get; init; }

    /// <summary>What was redacted, one line per place, such as <c>Request headers: Authorization</c>.</summary>
    public IReadOnlyList<string> Redacted { get; init; } = [];
}
