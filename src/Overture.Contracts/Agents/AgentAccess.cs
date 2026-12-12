namespace Overture.Contracts.Agents;

/// <summary>Which captures agents can see.</summary>
public enum AgentAccess
{
    /// <summary>None; agents can only read the app's status.</summary>
    None,

    /// <summary>Only the captures the user shares.</summary>
    Shared,

    /// <summary>Every capture.</summary>
    All
}
