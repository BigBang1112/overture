namespace Overture.Contracts.Agents;

/// <summary>
/// Offers the user a new rules script. Nothing runs until the user reviews the change in Overture and applies it.
/// </summary>
/// <param name="Script">The whole script, replacing the saved one.</param>
/// <param name="Summary">What the change does and why, shown to the user beside it.</param>
public sealed record ProposeRulesRequest(string Script, string Summary) : AgentRequest
{
    public const int MaxScriptLength = 256 * 1024;

    public const int MaxSummaryLength = 1000;
}
