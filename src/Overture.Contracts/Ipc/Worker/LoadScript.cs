namespace Overture.Contracts.Ipc.Worker;

/// <summary>Compiles a script; the worker keeps running the previous one if it fails.</summary>
public sealed record LoadScript(int Version, string Source) : WorkerCommand;
