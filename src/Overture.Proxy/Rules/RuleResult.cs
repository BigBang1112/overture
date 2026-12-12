using Overture.Contracts.Rules;

namespace Overture.Proxy.Rules;

/// <summary>A rule's run, still to be validated and applied, and the body it asked to send instead of the original.</summary>
internal sealed record RuleResult(CapturedRuleRun Run, byte[]? Body);
