using Overture.Contracts.Captures;
using Overture.Contracts.Rules;

namespace Overture.Desktop.Inspector;

/// <summary>What one rules hook did to a capture, in words for the inspector.</summary>
/// <param name="Summary">The hook, script version and outcome on one line.</param>
/// <param name="IsProblem">Whether the rule's changes were not applied, so the original message was forwarded.</param>
/// <param name="Changes">The changes, which were applied only when <paramref name="IsProblem"/> is false.</param>
/// <param name="Error">Why the original message was forwarded.</param>
/// <param name="BodyNote">Why the rule could not see the body, when there was one.</param>
internal sealed record RuleTrace(
    string Title,
    string Summary,
    bool IsProblem,
    string ChangesTitle,
    IReadOnlyList<string> Changes,
    string? Error,
    string? BodyNote)
{
    public bool HasChanges => Changes.Count > 0;

    /// <param name="side">"request" or "response".</param>
    /// <param name="body">The captured body, to tell whether there was one the rule could not see.</param>
    public static RuleTrace Create(CapturedRuleRun run, string side, string hook, CapturedBody? body)
    {
        var changes = run.Edits.Select(Describe).ToList();
        if (run.ReplacedBodyLength is not null)
        {
            changes.Add($"Replaced the body ({BodyFormatter.FormatSize(run.ReplacedBodyLength.Value)})");
        }

        if (run.AnsweredWith is not null)
        {
            changes.Add($"Answered with {Status(run.AnsweredWith.Value)} instead of sending the request to the server");
        }

        var applied = run.Outcome == RuleOutcome.Applied;
        string? bodyNote = null;
        if (!run.BodyOffered && body is not null && (body.Length > 0 || !body.IsComplete))
        {
            // Runs captured before the limit could be changed had the inline length as their limit.
            var limit = run.BodyLimit ?? RuleLimits.InlineBodyLength;
            bodyNote = $"The rule could not read or replace the {side} body. Overture offers bodies of up to " +
                $"{RuleLimits.Describe(limit)} that have a Content-Length" +
                (side == "request" ? " and don't wait for 100 Continue." : ".") +
                " You can change the limit in the Rules workspace.";
        }

        return new RuleTrace(
            char.ToUpperInvariant(side[0]) + side[1..] + " rule",
            $"{hook} · version {run.ScriptVersion} · {Outcome(run, changes.Count, side)}",
            !applied,
            applied ? "Changes" : "Requested changes, not applied",
            changes,
            run.Error,
            bodyNote);
    }

    /// <summary>A short summary for the Overview tab.</summary>
    public static string Brief(CapturedRuleRun run, string hook)
    {
        var count = run.Edits.Count + (run.ReplacedBodyLength is null ? 0 : 1);
        return run is { Outcome: RuleOutcome.Applied, AnsweredWith: { } status }
            ? $"{hook} answered with {Status(status)}"
            : $"{hook} {Outcome(run, count, null)}";
    }

    private static string Outcome(CapturedRuleRun run, int changes, string? side)
    {
        var forwarded = side is null ? string.Empty : $", so the original {side} was forwarded";
        return run.Outcome switch
        {
            RuleOutcome.Applied when run.AnsweredWith is not null => $"answered with {Status(run.AnsweredWith.Value)}",
            RuleOutcome.Applied when changes == 0 => "ran without changes",
            RuleOutcome.Applied => changes == 1 ? "applied 1 change" : $"applied {changes} changes",
            RuleOutcome.Failed => "failed" + forwarded,
            RuleOutcome.TimedOut => "timed out" + forwarded,
            RuleOutcome.InvalidEdit => "asked for a change Overture can't make" + forwarded,
            _ => run.Outcome.ToString()
        };
    }

    private static string Status(int code)
    {
        var phrase = HttpReasonPhrase.For(code);
        return phrase.Length == 0 ? code.ToString(System.Globalization.CultureInfo.InvariantCulture) : $"{code} {phrase}";
    }

    private static string Describe(HeaderEdit edit)
    {
        return edit.Kind switch
        {
            HeaderEditKind.Set => $"Set {edit.Name}: {edit.Value}",
            HeaderEditKind.Add => $"Added {edit.Name}: {edit.Value}",
            HeaderEditKind.Remove => $"Removed {edit.Name}",
            _ => $"{edit.Kind} {edit.Name}"
        };
    }
}
