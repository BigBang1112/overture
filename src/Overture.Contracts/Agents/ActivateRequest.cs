namespace Overture.Contracts.Agents;

/// <summary>
/// Sent by a second Overture app that the user started: the running app brings its window to the front, and the
/// second one exits. It needs no agent permission.
/// </summary>
public sealed record ActivateRequest : AgentRequest;
