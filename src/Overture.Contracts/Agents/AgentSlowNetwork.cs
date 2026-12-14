using Overture.Contracts.Throttling;

namespace Overture.Contracts.Agents;

/// <summary>The simulated slow network, as the app's Slow network settings show it.</summary>
/// <param name="On">Whether traffic is being slowed down.</param>
/// <param name="AllHosts">The limits for hosts without their own, kept while throttling is off.</param>
/// <param name="Hosts">Hosts with their own limits, in the order they are matched.</param>
public sealed record AgentSlowNetwork(bool On, NetworkLimits AllHosts, IReadOnlyList<HostLimits> Hosts);
