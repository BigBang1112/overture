namespace Overture.Contracts.Ipc.Commands;

/// <summary>Loads a C# rules script, or turns rules off.</summary>
/// <param name="Script">The <c>.csx</c> source, or <see langword="null"/> to stop running rules and the worker.</param>
public sealed record ConfigureRules(string? Script) : ProxyCommand;
