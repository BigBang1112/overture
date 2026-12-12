using Avalonia.Media;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;

namespace Overture.Desktop.Rules;

internal sealed class ScriptCompletionData(ScriptCompletion completion) : ICompletionData
{
    public IImage? Image => null;

    public string Text => completion.Text;

    public object Content => completion.Text;

    public object Description => $"{completion.Kind} · {completion.Description}";

    public double Priority => 0;

    public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
    {
        textArea.Document.Replace(completionSegment, Text);
    }
}
