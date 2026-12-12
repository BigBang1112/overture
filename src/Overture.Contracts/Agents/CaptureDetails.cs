namespace Overture.Contracts.Agents;

/// <param name="Text">The capture as a redacted summary, the same one the desktop's Copy menu offers.</param>
public sealed record CaptureDetails(AgentCaptureDetail Capture, string Text) : AgentReply;
