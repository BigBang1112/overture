using Overture.Contracts.Ipc.Worker;
using Overture.Contracts.Rules;

namespace Overture.Proxy.Rules;

/// <summary>A rule's run, still to be validated and applied, and the body it asked to send instead of the original.</summary>
/// <param name="Body">The replacement, when the worker sent it inline.</param>
/// <param name="File">
/// The replacement, when the worker wrote it to a file. Whoever gets the result owns the file: it hands it to the
/// <see cref="RuleBody"/> that forwards it, or disposes it.
/// </param>
/// <param name="Answer">
/// The response the rule gave instead of forwarding the request, if any; <paramref name="Body"/> or
/// <paramref name="File"/> then holds its body.
/// </param>
internal sealed record RuleResult(CapturedRuleRun Run, byte[]? Body, ReplacementFile? File = null, RuleAnswer? Answer = null)
{
    /// <summary>The length of the replacement body, or <see langword="null"/> if the rule kept the original.</summary>
    public int? ReplacementLength => Body?.Length ?? File?.Length;
}
