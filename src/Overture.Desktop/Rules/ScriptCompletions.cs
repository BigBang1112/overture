namespace Overture.Desktop.Rules;

/// <summary>Completion candidates and the span of the partial word they replace.</summary>
internal sealed record ScriptCompletions(int Start, int Length, IReadOnlyList<ScriptCompletion> Items)
{
    public static ScriptCompletions None { get; } = new(0, 0, []);
}
