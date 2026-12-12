namespace Overture.Contracts.Ipc.Events;

/// <param name="Port">The loopback port clients use as their HTTP proxy.</param>
/// <param name="SamplePort">The loopback port of the built-in sample server used by Test capture.</param>
public sealed record ProxyListening(int Port, int SamplePort) : ProxyEvent;
