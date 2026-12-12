namespace Overture.Contracts.Rules;

/// <summary>A compiler or load message about a rules script.</summary>
/// <param name="Line">The one-based line in the script, or 0 when the message has no location.</param>
/// <param name="Column">The one-based column in the script, or 0 when the message has no location.</param>
public sealed record ScriptDiagnostic(ScriptDiagnosticSeverity Severity, string Id, int Line, int Column, string Message);
