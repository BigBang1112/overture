namespace Overture.Contracts.Ipc.Events;

/// <summary>The proxy could not listen on the requested port and is exiting.</summary>
/// <param name="Reason">A user-facing explanation, such as the port being in use.</param>
public sealed record ListenFailed(int Port, string Reason) : ProxyEvent;
