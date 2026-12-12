using Overture.Contracts.Captures;

namespace Overture.Contracts.Ipc.Worker;

/// <summary>The response a rule sees, with the method and URL of the request it answers.</summary>
/// <param name="Body">The body as sent, still content-encoded, or <see langword="null"/> when it is not offered to rules.</param>
public sealed record RuleResponse(
    string Method, string Url, int StatusCode, IReadOnlyList<CapturedHeader> Headers, byte[]? Body);
