using Overture.Contracts.Rules;

namespace Overture.Contracts.Agents;

/// <summary>What a rule did to one message of a shared capture.</summary>
/// <param name="ChangedHeaders">The names of the header fields the rule set, added or removed; values are left out.</param>
/// <param name="ReplacedBodyLength">The length of the body the rule put in place of the original, if it did.</param>
/// <param name="Error">Why the original message was forwarded instead, redacted.</param>
public sealed record AgentRuleRun(
    int ScriptVersion, RuleOutcome Outcome, IReadOnlyList<string> ChangedHeaders, int? ReplacedBodyLength, string? Error)
{
    /// <summary>The status code the rule answered with, when it answered the request without contacting the server.</summary>
    public int? AnsweredWith { get; init; }
}
