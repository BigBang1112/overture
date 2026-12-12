using Overture.Contracts.Captures;

namespace Overture.Contracts.Ipc.Worker;

/// <summary>The request a rule sees.</summary>
/// <param name="Url">The absolute URL, including the scheme the client used.</param>
/// <param name="Body">The body as sent, still content-encoded, or <see langword="null"/> when it is not offered to rules.</param>
public sealed record RuleRequest(string Method, string Url, IReadOnlyList<CapturedHeader> Headers, byte[]? Body);
