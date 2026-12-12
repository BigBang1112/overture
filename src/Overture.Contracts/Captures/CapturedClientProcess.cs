namespace Overture.Contracts.Captures;

/// <summary>The local process that owned the client socket when the proxy accepted the connection.</summary>
public sealed record CapturedClientProcess(int Id, string? Name);
