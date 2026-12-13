namespace Overture.Desktop.Inspector;

/// <param name="StartsGroup">Whether the field begins a new group, such as timing or TLS, and gets space above it.</param>
internal sealed record InspectorField(string Label, string Value, bool StartsGroup = false);
