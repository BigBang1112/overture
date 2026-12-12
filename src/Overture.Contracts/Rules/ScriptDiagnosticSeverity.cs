using System.Text.Json.Serialization;

namespace Overture.Contracts.Rules;

[JsonConverter(typeof(JsonStringEnumConverter<ScriptDiagnosticSeverity>))]
public enum ScriptDiagnosticSeverity
{
    Warning,
    Error
}
