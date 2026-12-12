namespace Overture.Contracts.Agents;

/// <summary>A control request succeeded.</summary>
/// <param name="Message">What changed, written for the agent and the user it works for.</param>
public sealed record AgentDone(string Message) : AgentReply;
