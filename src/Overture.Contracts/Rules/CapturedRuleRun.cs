namespace Overture.Contracts.Rules;

/// <summary>What a rules hook did to one message.</summary>
/// <param name="ScriptVersion">The version of the script that ran, as <see cref="Ipc.Events.RulesChanged"/> reports it.</param>
/// <param name="Edits">The header edits the rule asked for; applied only when the outcome is <see cref="RuleOutcome.Applied"/>.</param>
/// <param name="Error">Why the original message was forwarded instead.</param>
public sealed record CapturedRuleRun(int ScriptVersion, RuleOutcome Outcome, IReadOnlyList<HeaderEdit> Edits, string? Error)
{
    /// <summary>The length of the body the rule put in place of the original, if it replaced it.</summary>
    public int? ReplacedBodyLength { get; init; }

    /// <summary>Whether the rule could read the body; see <see cref="RuleLimits.MaxBodyLength"/>.</summary>
    public bool BodyOffered { get; init; }
}
