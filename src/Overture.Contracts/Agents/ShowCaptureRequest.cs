namespace Overture.Contracts.Agents;

/// <summary>Selects a capture in the app, so the user sees the one the agent means.</summary>
public sealed record ShowCaptureRequest(long Id) : AgentRequest;
