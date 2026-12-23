namespace Overture.Desktop.Rules;

/// <summary>Completion candidates and the span of the partial word they replace.</summary>
internal sealed record ScriptCompletions(int Start, int Length, IReadOnlyList<ScriptCompletion> Items)
{
    /// <summary>Whether the candidates are the contents of a string, where names can contain hyphens.</summary>
    public bool InString { get; init; }

    public static ScriptCompletions None { get; } = new(0, 0, []);
}
