namespace Overture.Desktop.Rules;

/// <summary>One completion candidate; overloads share one entry.</summary>
/// <param name="Kind">What the symbol is, such as Method or Property, for the list's detail text.</param>
/// <param name="Description">The symbol's signature, with the number of other overloads.</param>
internal sealed record ScriptCompletion(string Text, string Kind, string Description)
{
    /// <summary>The type of the value the candidate stands for, or that a method returns; null when it has none.</summary>
    public string? ValueType { get; init; }

    /// <summary>What is inserted instead of <see cref="Text"/>, with LF line endings, when that is more than the text.</summary>
    public string? Insertion { get; init; }

    /// <summary>How far before the end of the insertion the caret goes.</summary>
    public int CaretFromEnd { get; init; }

    /// <summary>
    /// Whether typing on, such as a space or a parenthesis, accepts the candidate. When false only Enter, Tab or a
    /// click does: what was typed can be meant literally, or the insertion doesn't fit before it.
    /// </summary>
    public bool AcceptedByTyping { get; init; } = true;
}
