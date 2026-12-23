using Overture.Contracts.Agents;
using Overture.Contracts.Rules;
using Overture.Contracts.Throttling;

namespace Overture.Desktop.Settings;

/// <summary>Choices the desktop remembers between runs.</summary>
internal sealed record DesktopSettings
{
    /// <summary>The loopback port clients use as their proxy.</summary>
    public int ProxyPort { get; init; } = Contracts.ProxyPort.Default;

    public bool InspectionEnabled { get; init; }

    public IReadOnlyList<string> ExcludedHosts { get; init; } = [];

    /// <summary>Exact host names whose invalid certificates HTTPS inspection accepts.</summary>
    public IReadOnlyList<string> InvalidCertificateHosts { get; init; } = [];

    /// <summary>Whether the user chose not to set up HTTPS inspection when first asked.</summary>
    public bool InspectionSetupDismissed { get; init; }

    /// <summary>Whether the proxy runs the saved rules script.</summary>
    public bool RulesEnabled { get; init; }

    /// <summary>The largest body rules can read or replace, in MiB.</summary>
    public int RulesBodyLimitMiB { get; init; } = RuleLimits.DefaultBodyMiB;

    /// <summary>The simulated slow network for all hosts. Throttling itself starts off each run.</summary>
    public NetworkLimits ThrottleAllHosts { get; init; } = NetworkLimits.None;

    /// <summary>Hosts with limits of their own, in the order they are matched.</summary>
    public IReadOnlyList<HostLimits> ThrottledHosts { get; init; } = [];

    /// <summary>Names redacted in shared captures, besides the built-in ones.</summary>
    public IReadOnlyList<string> RedactedNames { get; init; } = [];

    /// <summary>Which captures agents can see through the MCP helper.</summary>
    public AgentAccess AgentAccess { get; init; }

    /// <summary>How much of every capture agents see when they can see all captures.</summary>
    public AgentDetail AgentDetail { get; init; }

    /// <summary>Whether agents may pause and resume recording and select requests.</summary>
    public bool AgentControl { get; init; }

    /// <summary>Whether agents may read the rules script and propose changes, which the user reviews before they run.</summary>
    public bool AgentRules { get; init; }

    /// <summary>Whether the request filter also searches headers and bodies.</summary>
    public bool SearchHeadersAndBodies { get; init; }

    /// <summary>
    /// Whether captures are kept when the desktop closes, for the next run to show again. Null until the user chooses,
    /// and after settings that couldn't be read: captures aren't kept then, but ones kept earlier are still shown and stay.
    /// </summary>
    public bool? KeepCaptures { get; init; }

    /// <summary>Whether an installed copy looks for new releases by itself.</summary>
    public bool CheckForUpdates { get; init; } = true;
}
