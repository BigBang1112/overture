namespace Overture.Contracts.Agents;

/// <summary>What the user did with the latest script an agent proposed.</summary>
public enum RulesProposalState
{
    /// <summary>The user hasn't decided yet.</summary>
    Pending,

    /// <summary>The user applied it: it is the saved script, and runs when rules are on.</summary>
    Applied,

    /// <summary>The user discarded it.</summary>
    Discarded
}
