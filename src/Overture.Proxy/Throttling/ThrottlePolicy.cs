using Overture.Contracts.Ipc.Commands;
using Overture.Contracts.Throttling;
using Overture.Proxy.Transport;

namespace Overture.Proxy.Throttling;

/// <summary>Decides how much each request is slowed down to simulate a slow network.</summary>
internal sealed class ThrottlePolicy(ILogger logger)
{
    /// <summary>The host rules in order, then the rule for all hosts, whose host is null.</summary>
    private volatile NetworkThrottle[] _rules = [];

    /// <summary>
    /// Replaces the limits. Exchanges already under way keep the limits they started with; new ones get the new
    /// limits, with bandwidth no longer shared with the old ones.
    /// </summary>
    public void Configure(ConfigureThrottling command)
    {
        var rules = command.Hosts
            .Select(rule => (Host: HostPatterns.Normalize(rule.Host), rule.Limits))
            .Where(rule => rule.Host.Length > 0 && rule.Limits.IsValid)
            .DistinctBy(rule => rule.Host, StringComparer.Ordinal)
            .Select(rule => new NetworkThrottle(rule.Host, rule.Limits))
            .ToList();
        var allHosts = command.AllHosts.IsValid ? command.AllHosts : NetworkLimits.None;
        rules.Add(new NetworkThrottle(null, allHosts));
        _rules = [.. rules];
        ProxyLog.ThrottlingChanged(logger, allHosts.Describe(), rules.Count - 1);
    }

    /// <summary>The limits for a request to <paramref name="host"/>, or <see langword="null"/> for full speed.</summary>
    public NetworkThrottle? For(string host)
    {
        foreach (var rule in _rules)
        {
            if (rule.Host is null || HostPatterns.Matches(rule.Host, host))
            {
                return rule.Limits.IsNone ? null : rule;
            }
        }

        return null;
    }
}
