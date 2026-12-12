using Overture.Contracts.Rules;

namespace Overture.Contracts.Ipc.Worker;

/// <param name="ScriptVersion">The script that ran, which can be older than the latest load.</param>
/// <param name="Edits">The header edits in the order the rule made them.</param>
/// <param name="Body">The replacement body, or <see langword="null"/> when the rule left the body unchanged.</param>
/// <param name="Error">The exception the rule threw, if any; the proxy then forwards the original.</param>
public sealed record RuleCompleted(
    long CallId, int ScriptVersion, IReadOnlyList<HeaderEdit> Edits, byte[]? Body, string? Error) : WorkerReply;
