namespace Overture.Contracts.Ipc.Events;

public sealed record RecordingChanged(bool IsRecording) : ProxyEvent;
