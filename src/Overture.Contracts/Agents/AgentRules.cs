using Overture.Contracts.Rules;

namespace Overture.Contracts.Agents;

/// <summary>The saved rules script and how the proxy is running it.</summary>
public sealed record AgentRules : AgentReply
{
    /// <summary>The saved script, which the proxy runs when <see cref="RunRules"/> is on.</summary>
    public required string Script { get; init; }

    /// <summary>Whether the user turned on Run rules.</summary>
    public bool RunRules { get; init; }

    /// <summary>The state as the Rules tab shows it, such as the running version or why the script isn't running.</summary>
    public required string Status { get; init; }

    /// <summary>Compiler and load messages the proxy reported for the saved script.</summary>
    public IReadOnlyList<ScriptDiagnostic> Problems { get; init; } = [];

    /// <summary>Whether the user has edits in the Rules tab that aren't saved; agents see only the saved script.</summary>
    public bool HasUnsavedEdits { get; init; }

    /// <summary>What the user did with the latest proposal, or null when no agent proposed one since Overture started.</summary>
    public RulesProposalState? LastProposal { get; init; }

    /// <summary>The script API, written for agents.</summary>
    public required string ApiReference { get; init; }
}
