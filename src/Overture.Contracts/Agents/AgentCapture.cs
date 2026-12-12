using Overture.Contracts.Captures;

namespace Overture.Contracts.Agents;

/// <summary>A capture as agents see it in lists. The URL is redacted.</summary>
public sealed record AgentCapture
{
    public required long Id { get; init; }

    public required CaptureKind Kind { get; init; }

    public required CaptureState State { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    public required string Method { get; init; }

    public required string Url { get; init; }

    public required string Host { get; init; }

    public int? StatusCode { get; init; }

    public double? DurationMilliseconds { get; init; }

    /// <summary>How much of this capture agents can see.</summary>
    public required AgentDetail Detail { get; init; }
}
