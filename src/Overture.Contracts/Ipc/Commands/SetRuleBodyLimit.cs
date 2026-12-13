using Overture.Contracts.Rules;

namespace Overture.Contracts.Ipc.Commands;

/// <summary>
/// Changes the largest body rules can read or write, for rule calls from now on, without reloading the script. The
/// proxy ignores a value <see cref="RuleLimits.IsValidBodyLimit"/> rejects.
/// </summary>
public sealed record SetRuleBodyLimit(int Mebibytes) : ProxyCommand;
