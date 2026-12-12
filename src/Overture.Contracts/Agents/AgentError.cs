namespace Overture.Contracts.Agents;

/// <param name="Message">What happened and what to do, written for the agent and the user it works for.</param>
public sealed record AgentError(AgentErrorCode Code, string Message) : AgentReply;
