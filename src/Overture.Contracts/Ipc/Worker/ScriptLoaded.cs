using Overture.Contracts.Rules;

namespace Overture.Contracts.Ipc.Worker;

/// <param name="Succeeded">Whether the script compiled and its top-level code ran; if not, the previous script stays.</param>
/// <param name="HasRequestRule">Whether the script defines <c>OnRequest</c>, so the proxy can skip calls when it doesn't.</param>
public sealed record ScriptLoaded(
    int Version, bool Succeeded, bool HasRequestRule, IReadOnlyList<ScriptDiagnostic> Diagnostics) : WorkerReply;
