namespace Overture.Contracts.Ipc.Events;

public sealed record CapturesDropped(long Count) : ProxyEvent;
