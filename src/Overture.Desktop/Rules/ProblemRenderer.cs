using Avalonia;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace Overture.Desktop.Rules;

/// <summary>Draws wavy underlines under the spans that problems are about.</summary>
internal sealed class ProblemRenderer(Func<bool, IBrush> brushFor) : IBackgroundRenderer
{
    private const double WaveLength = 4;
    private const double WaveHeight = 2;

    public IReadOnlyList<ScriptProblem> Problems { get; set; } = [];

    public KnownLayer Layer => KnownLayer.Selection;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        var length = textView.Document?.TextLength ?? 0;
        if (!textView.VisualLinesValid || length == 0)
        {
            return;
        }

        foreach (var problem in Problems.Where(problem => problem.Start >= 0))
        {
            // Problems at the very end, such as a missing semicolon, still underline the character before them.
            var start = Math.Min(problem.Start, length - 1);
            var end = Math.Clamp(problem.Start + Math.Max(problem.Length, 1), start + 1, length);
            var segment = new TextSegment { StartOffset = start, EndOffset = end };
            var pen = new Pen(brushFor(problem.IsError), 1);
            foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment))
            {
                drawingContext.DrawGeometry(null, pen, Wave(rect.BottomLeft, rect.Width));
            }
        }
    }

    private static StreamGeometry Wave(Point start, double width)
    {
        var geometry = new StreamGeometry();
        using var context = geometry.Open();
        var baseline = start.Y - WaveHeight;
        context.BeginFigure(new Point(start.X, baseline), false);
        var up = true;
        for (var x = start.X + (WaveLength / 2); x <= start.X + Math.Max(width, WaveLength); x += WaveLength / 2)
        {
            context.LineTo(new Point(x, up ? baseline - WaveHeight : baseline));
            up = !up;
        }

        context.EndFigure(false);
        return geometry;
    }
}
