using Overture.Contracts.Captures;

namespace Overture.Contracts.Ipc.Worker;

/// <summary>The request a rule sees.</summary>
/// <param name="Url">The absolute URL, including the scheme the client used.</param>
/// <param name="Body">
/// The body as sent, still content-encoded, when it is offered to rules and no longer than
/// <see cref="Rules.RuleLimits.InlineBodyLength"/>; otherwise <see langword="null"/>.
/// </param>
/// <param name="BodyPath">
/// When the offered body is too long to send inline, the proxy's file that holds it. The worker only reads it.
/// </param>
/// <param name="BodyLimit">
/// The largest body the rule can set, in bytes, or <see langword="null"/> for
/// <see cref="Rules.RuleLimits.InlineBodyLength"/>.
/// </param>
public sealed record RuleRequest(
    string Method, string Url, IReadOnlyList<CapturedHeader> Headers, byte[]? Body, string? BodyPath = null,
    int? BodyLimit = null);
