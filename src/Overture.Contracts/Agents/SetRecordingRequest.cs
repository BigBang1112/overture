namespace Overture.Contracts.Agents;

/// <summary>Pauses or resumes recording, as the app's Pause and Resume buttons do. Traffic is forwarded either way.</summary>
public sealed record SetRecordingRequest(bool IsRecording) : AgentRequest;
