using Avalonia.Media;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;

namespace Overture.Desktop.Rules;

internal sealed class ScriptCompletionData(ScriptCompletion completion, Func<string, IBrush> findBrush) : ICompletionData
{
    public IImage? Image => field ??= CompletionIcons.For(completion.Kind, findBrush);

    public string Text => completion.Text;

    public object Content => completion.Text;

    /// <summary>The type shown at the right edge of the list.</summary>
    public string? ValueType => completion.ValueType;

    public object Description => $"{completion.Kind} · {completion.Description}";

    /// <summary>Whether typing on, rather than choosing the candidate, accepts it.</summary>
    public bool AcceptedByTyping => completion.AcceptedByTyping;

    public double Priority => 0;

    public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
    {
        var document = textArea.Document;
        var newLine = TextUtilities.GetNewLineFromDocument(document, textArea.Caret.Line);
        var insertion = (completion.Insertion ?? Text).ReplaceLineEndings(newLine);
        var start = completionSegment.Offset;
        document.Replace(completionSegment, insertion);
        if (completion.CaretFromEnd > 0)
        {
            var after = insertion[^completion.CaretFromEnd..];
            textArea.Caret.Offset = start + insertion.Length - after.Length;
        }
    }
}
