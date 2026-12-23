using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace Overture.Desktop.Inspector;

/// <summary>Marks every occurrence of the search term on the lines an editor shows.</summary>
internal sealed class SearchMatchRenderer(Func<IBrush> brush) : IBackgroundRenderer
{
    /// <summary>The text to mark, ignoring case; null or empty marks nothing.</summary>
    public string? Term { get; set; }

    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        var document = textView.Document;
        if (Term is not { Length: > 0 } term || document is null || !textView.VisualLinesValid ||
            textView.VisualLines.Count == 0)
        {
            return;
        }

        // Only the lines on screen are searched, so a body of many megabytes costs no more than a short one.
        var start = textView.VisualLines[0].FirstDocumentLine.Offset;
        var end = textView.VisualLines[^1].LastDocumentLine.EndOffset;
        var fill = brush();
        foreach (var index in SearchHighlight.Find(document.GetText(start, end - start), term))
        {
            var segment = new TextSegment { StartOffset = start + index, Length = term.Length };
            foreach (var rectangle in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment))
            {
                drawingContext.FillRectangle(fill, rectangle);
            }
        }
    }
}
