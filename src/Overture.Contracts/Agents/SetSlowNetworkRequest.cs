using Overture.Contracts.Throttling;

namespace Overture.Contracts.Agents;

/// <summary>
/// Turns the simulated slow network on or off, as the app's Slow network settings do, and optionally changes its
/// limits first. Throttling slows down traffic through the proxy; it never stops it.
/// </summary>
/// <param name="On">Whether traffic is slowed down from the next request on.</param>
public sealed record SetSlowNetworkRequest(bool On) : AgentRequest
{
    /// <summary>The most host rules an agent can set.</summary>
    public const int MaxHosts = 100;

    /// <summary>New limits for all hosts, or null to keep the saved ones.</summary>
    public NetworkLimits? AllHosts { get; init; }

    /// <summary>New host rules in place of all the saved ones, or null to keep them.</summary>
    public IReadOnlyList<HostLimits>? Hosts { get; init; }
}
