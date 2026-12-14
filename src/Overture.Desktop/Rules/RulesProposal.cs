namespace Overture.Desktop.Rules;

/// <summary>A rules script an agent proposed, waiting for the user to review it.</summary>
/// <param name="Summary">What the agent says the change does.</param>
internal sealed record RulesProposal(string Script, string Summary);
