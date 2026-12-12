namespace Overture.Contracts.Ipc.Commands;

public sealed record SetRecording(bool IsRecording) : ProxyCommand;
