using Overture.Contracts.Rules;

namespace Overture.Contracts.Ipc.Events;

/// <summary>The result of the latest <see cref="Commands.ConfigureRules"/>.</summary>
/// <param name="Enabled">Whether a script is running.</param>
/// <param name="ActiveVersion">The version of the running script, which stays the last valid one after a failed load.</param>
/// <param name="SubmittedVersion">The version given to the latest submitted script.</param>
/// <param name="Diagnostics">Compiler messages for the latest submitted script.</param>
/// <param name="Error">Why the latest submitted script is not running.</param>
public sealed record RulesChanged(
    bool Enabled,
    int? ActiveVersion,
    int? SubmittedVersion,
    IReadOnlyList<ScriptDiagnostic> Diagnostics,
    string? Error) : ProxyEvent;
