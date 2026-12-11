namespace Overture.Contracts;

public sealed record RecordingChanged(bool IsRecording) : ProxyEvent;
