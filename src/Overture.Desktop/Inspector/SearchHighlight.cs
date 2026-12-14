using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Overture.Desktop.Inspector;

/// <summary>
/// Marks the request filter's text in the inspector. <see cref="TermProperty"/> is set once at the top and inherited;
/// text blocks show their text through <see cref="TextProperty"/> so the matches can be marked.
/// </summary>
internal static class SearchHighlight
{
    public const string MatchBrushKey = "SearchMatch";

    /// <summary>The text to mark, ignoring case; null or empty marks nothing.</summary>
    public static readonly AttachedProperty<string?> TermProperty =
        AvaloniaProperty.RegisterAttached<Control, string?>("Term", typeof(SearchHighlight), inherits: true);

    /// <summary>The text a text block shows, with the term marked.</summary>
    public static readonly AttachedProperty<string?> TextProperty =
        AvaloniaProperty.RegisterAttached<TextBlock, string?>("Text", typeof(SearchHighlight));

    static SearchHighlight()
    {
        TextProperty.Changed.AddClassHandler<TextBlock>((block, _) => Show(block));
        TermProperty.Changed.AddClassHandler<TextBlock>((block, _) => Show(block));
    }

    public static string? GetTerm(Control control)
    {
        return control.GetValue(TermProperty);
    }

    public static void SetTerm(Control control, string? value)
    {
        control.SetValue(TermProperty, value);
    }

    public static string? GetText(TextBlock block)
    {
        return block.GetValue(TextProperty);
    }

    public static void SetText(TextBlock block, string? value)
    {
        block.SetValue(TextProperty, value);
    }

    /// <summary>Where the term occurs in the text, ignoring case, without overlaps.</summary>
    public static IEnumerable<int> Find(string text, string? term)
    {
        if (string.IsNullOrEmpty(term))
        {
            yield break;
        }

        var index = text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
        while (index >= 0)
        {
            yield return index;
            index = text.IndexOf(term, index + term.Length, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>The brush that marks matches in the control's theme.</summary>
    public static IBrush MatchBrush(Control control)
    {
        return control.TryFindResource(MatchBrushKey, control.ActualThemeVariant, out var value) && value is IBrush brush
            ? brush
            : Brushes.Gold;
    }

    private static void Show(TextBlock block)
    {
        // The term reaches every text block below where it is set; only those showing their text through this class
        // are marked, and the rest keep their own text.
        if (!block.IsSet(TextProperty))
        {
            return;
        }

        var text = GetText(block) ?? string.Empty;
        var term = GetTerm(block);
        var matches = Find(text, term).ToList();
        if (matches.Count == 0)
        {
            block.Inlines = null;
            block.Text = text;
            return;
        }

        var inlines = new InlineCollection();
        var position = 0;
        foreach (var index in matches)
        {
            if (index > position)
            {
                inlines.Add(new Run(text[position..index]));
            }

            var match = new Run(text.Substring(index, term!.Length));
            // Follows the theme, like the rest of the inspector.
            match.Bind(TextElement.BackgroundProperty, block.GetResourceObservable(MatchBrushKey));
            inlines.Add(match);
            position = index + term.Length;
        }

        if (position < text.Length)
        {
            inlines.Add(new Run(text[position..]));
        }

        block.Inlines = inlines;
    }
}
