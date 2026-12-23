using Avalonia;
using Avalonia.Media;

namespace Overture.Desktop.Rules;

/// <summary>The icons of completion candidates. Shape and color both tell the kinds apart.</summary>
internal static class CompletionIcons
{
    private const string Cube = "M8,1.8 L13.5,4.9 V11.1 L8,14.2 L2.5,11.1 V4.9 Z M2.5,4.9 L8,8 L13.5,4.9 M8,8 V14.2";
    private const string Wrench =
        "M13.7,4.7 L11.3,5.7 L10.3,4.7 L11.3,2.3 A3.4,3.4 0 0 0 7.6,6.7 L3,11.3 A1.2,1.2 0 0 0 4.7,13 L9.3,8.4 A3.4,3.4 0 0 0 13.7,4.7 Z";
    private const string Box = "M2.5,4.5 H13.5 V11.5 H2.5 Z M5.5,8 H10.5";
    private const string Brackets = "M5.5,3 H3 V13 H5.5 M10.5,3 H13 V13 H10.5 M6,8 H10";
    private const string Hierarchy =
        "M5.5,2.5 H10.5 V6 H5.5 Z M2,10.5 H6.5 V13.5 H2 Z M9.5,10.5 H14 V13.5 H9.5 Z M8,6 V8.3 M4.2,10.5 V8.3 H11.8 V10.5";
    private const string Plug = "M2.5,8 A3,3 0 1 0 8.5,8 A3,3 0 1 0 2.5,8 M8.5,8 H13.5 M13.5,5.5 V10.5";
    private const string List = "M3,4 H4 M6.5,4 H13 M3,8 H4 M6.5,8 H13 M3,12 H4 M6.5,12 H13";
    private const string Braces =
        "M6,2.5 Q4,2.5 4,4.5 V6.5 Q4,8 2.5,8 Q4,8 4,9.5 V11.5 Q4,13.5 6,13.5 M10,2.5 Q12,2.5 12,4.5 V6.5 Q12,8 13.5,8 Q12,8 12,9.5 V11.5 Q12,13.5 10,13.5";
    private const string Bolt = "M9,1.8 L4,9 H7.5 L7,14.2 L12,7 H8.5 Z";
    private const string Angles = "M5.5,4.5 L2,8 L5.5,11.5 M10.5,4.5 L14,8 L10.5,11.5";
    private const string Play = "M5,3 L12.5,8 L5,13 Z";
    private const string Lines = "M3,5 H13 M3,8 H13 M3,11 H9";

    /// <param name="kind">The candidate's <see cref="ScriptCompletion.Kind"/>.</param>
    /// <param name="findBrush">Finds a brush resource in the editor's current theme.</param>
    public static IImage For(string kind, Func<string, IBrush> findBrush)
    {
        var (shape, brush) = kind switch
        {
            "Method" => (Cube, "CompletionMethod"),
            "Property" => (Wrench, "CompletionProperty"),
            "Field" or "Constant" => (Box, "CaptureAccent"),
            "Local" or "Parameter" or "Argument" => (Brackets, "CaptureAccent"),
            "Class" or "Struct" => (Hierarchy, "CompletionType"),
            "Interface" => (Plug, "CompletionType"),
            "Enum" => (List, "CompletionType"),
            "Namespace" => (Braces, "CaptureMuted"),
            "Event" => (Bolt, "CompletionType"),
            "Rule" => (Play, "CompletionMethod"),
            "Keyword" => (Angles, "CaptureMuted"),
            _ => (Lines, "CaptureMuted")
        };
        return new DrawingImage(new DrawingGroup
        {
            Children =
            {
                // Keeps every icon the same size, whatever its shape covers.
                new GeometryDrawing { Brush = Brushes.Transparent, Geometry = new RectangleGeometry(new Rect(0, 0, 16, 16)) },
                new GeometryDrawing
                {
                    Pen = new Pen(findBrush(brush), 1.3, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round),
                    Geometry = Geometry.Parse(shape)
                }
            }
        });
    }
}
