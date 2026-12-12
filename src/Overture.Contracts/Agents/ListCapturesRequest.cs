namespace Overture.Contracts.Agents;

/// <summary>Lists visible captures, newest first.</summary>
public sealed record ListCapturesRequest : AgentRequest
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;

    /// <summary>Only captures to this host, without case.</summary>
    public string? Host { get; init; }

    /// <summary>Only responses of this class, 1 to 5, as in 4 for 4xx.</summary>
    public int? StatusClass { get; init; }

    /// <summary>Only this method, without case.</summary>
    public string? Method { get; init; }

    /// <summary>Only captures with a greater ID, to ask for what arrived since an earlier call.</summary>
    public long? NewerThan { get; init; }

    /// <summary>Only captures with a smaller ID: the <see cref="CaptureList.NextBefore"/> of the previous page.</summary>
    public long? Before { get; init; }

    public int Limit { get; init; } = DefaultLimit;
}
