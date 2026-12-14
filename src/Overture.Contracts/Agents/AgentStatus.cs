namespace Overture.Contracts.Agents;

/// <summary>The desktop's state, which agents can read whatever they may see of captures.</summary>
public sealed record AgentStatus : AgentReply
{
    /// <summary>The proxy address clients use, or null while the proxy isn't listening.</summary>
    public string? ProxyAddress { get; init; }

    /// <summary>The listening state as the app shows it, such as Listening or why it stopped.</summary>
    public required string Listening { get; init; }

    public bool IsRecording { get; init; }

    public bool HttpsInspection { get; init; }

    public AgentAccess Access { get; init; }

    /// <summary>The detail agents see of every capture when <see cref="Access"/> is All; otherwise null.</summary>
    public AgentDetail? DetailForAll { get; init; }

    /// <summary>The simulated slow network; null where the app has none, as in some tests.</summary>
    public AgentSlowNetwork? SlowNetwork { get; init; }

    /// <summary>Whether agents may pause and resume recording, change the slow network, and select requests.</summary>
    public bool AgentControl { get; init; }

    /// <summary>Whether agents may read the rules script and propose changes for the user to review.</summary>
    public bool AgentRules { get; init; }
}
