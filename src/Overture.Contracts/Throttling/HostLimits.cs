namespace Overture.Contracts.Throttling;

/// <summary>Limits for one host or <c>*.domain</c> pattern, in place of the limits for all hosts.</summary>
/// <param name="Limits">The host's limits; <see cref="NetworkLimits.None"/> keeps the host at full speed.</param>
public sealed record HostLimits(string Host, NetworkLimits Limits);
