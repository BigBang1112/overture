using Overture.Contracts.Rules;

namespace Overture.Contracts.Ipc.Worker;

/// <param name="ScriptVersion">The script that ran, which can be older than the latest load.</param>
/// <param name="Edits">The header edits in the order the rule made them.</param>
/// <param name="Body">
/// The replacement body when it is no longer than <see cref="RuleLimits.InlineBodyLength"/>, or
/// <see langword="null"/> when the rule left the body unchanged or the replacement is in a file.
/// </param>
/// <param name="Error">The exception the rule threw, if any; the proxy then forwards the original.</param>
/// <param name="FileBodyLength">
/// The length of the replacement the worker wrote to <see cref="ReplacementFiles.PathFor"/>, or
/// <see langword="null"/> when it wrote none.
/// </param>
/// <param name="Answer">
/// The response the rule gave instead of letting the request reach the server, if it did. <paramref name="Body"/> or
/// the file then holds the answer's body rather than a replacement request body; neither means an empty body.
/// </param>
public sealed record RuleCompleted(
    long CallId, int ScriptVersion, IReadOnlyList<HeaderEdit> Edits, byte[]? Body, string? Error,
    int? FileBodyLength = null, RuleAnswer? Answer = null) : WorkerReply;
