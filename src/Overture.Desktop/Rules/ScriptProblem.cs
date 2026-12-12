using System.Globalization;
using Overture.Contracts.Rules;

namespace Overture.Desktop.Rules;

/// <summary>A compiler or load message shown in the editor.</summary>
/// <param name="Start">The offset of the span the message is about, or -1 when it has none.</param>
/// <param name="Line">The one-based line, or 0 when the message has no location.</param>
internal sealed record ScriptProblem(
    ScriptDiagnosticSeverity Severity, string Id, string Message, int Start, int Length, int Line, int Column)
{
    public bool IsError => Severity == ScriptDiagnosticSeverity.Error;

    public string Location => Line == 0
        ? "Script"
        : string.Create(CultureInfo.InvariantCulture, $"Line {Line}, column {Column}");

    public string SeverityText => IsError ? "Error" : "Warning";
}
