namespace Overture.Contracts.Agents;

/// <summary>Waits for the next visible capture that matches and has finished, as a <see cref="CaptureDetails"/>.</summary>
public sealed record WaitForCaptureRequest : AgentRequest
{
    public const int DefaultTimeoutSeconds = 30;
    public const int MaxTimeoutSeconds = 60;

    /// <summary>Only captures to this host, without case.</summary>
    public string? Host { get; init; }

    /// <summary>Only responses of this class, 1 to 5, as in 4 for 4xx.</summary>
    public int? StatusClass { get; init; }

    /// <summary>Only this method, without case.</summary>
    public string? Method { get; init; }

    /// <summary>
    /// Only captures with a greater ID. Null means captures newer than the newest one when the desktop gets the
    /// request.
    /// </summary>
    public long? After { get; init; }

    public int TimeoutSeconds { get; init; } = DefaultTimeoutSeconds;
}
