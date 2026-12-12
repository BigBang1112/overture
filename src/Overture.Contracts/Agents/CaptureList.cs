namespace Overture.Contracts.Agents;

/// <param name="Captures">The matching captures, newest first.</param>
/// <param name="NextBefore">Pass as <see cref="ListCapturesRequest.Before"/> for the next page; null on the last.</param>
public sealed record CaptureList(IReadOnlyList<AgentCapture> Captures, long? NextBefore) : AgentReply;
