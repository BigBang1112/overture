using Overture.Contracts.Throttling;

namespace Overture.Contracts.Ipc.Commands;

/// <summary>
/// Slows traffic down to simulate a slow network, from the next request on. A request to a host that matches one of
/// <paramref name="Hosts"/> gets the first match's limits, and any other gets <paramref name="AllHosts"/>. The proxy
/// ignores limits that are not <see cref="NetworkLimits.IsValid"/>.
/// </summary>
public sealed record ConfigureThrottling(NetworkLimits AllHosts, IReadOnlyList<HostLimits> Hosts) : ProxyCommand
{
    public static ConfigureThrottling Off { get; } = new(NetworkLimits.None, []);
}
