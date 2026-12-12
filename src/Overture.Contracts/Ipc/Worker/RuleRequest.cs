using Overture.Contracts.Captures;

namespace Overture.Contracts.Ipc.Worker;

/// <summary>The request head a rule sees.</summary>
/// <param name="Url">The absolute URL, including the scheme the client used.</param>
public sealed record RuleRequest(string Method, string Url, IReadOnlyList<CapturedHeader> Headers);
