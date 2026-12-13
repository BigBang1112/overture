using Overture.Contracts.Captures;

namespace Overture.Contracts.Ipc.Worker;

/// <summary>The response a rule sees, with the method and URL of the request it answers.</summary>
/// <param name="Body">Like <see cref="RuleRequest.Body"/>.</param>
/// <param name="BodyPath">Like <see cref="RuleRequest.BodyPath"/>.</param>
/// <param name="BodyLimit">Like <see cref="RuleRequest.BodyLimit"/>.</param>
public sealed record RuleResponse(
    string Method, string Url, int StatusCode, IReadOnlyList<CapturedHeader> Headers, byte[]? Body,
    string? BodyPath = null, int? BodyLimit = null);
