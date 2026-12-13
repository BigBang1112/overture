using System.Text;

namespace Overture.Desktop.Inspector;

/// <summary>
/// Text prepared for <see cref="PayloadEditor"/>. The editor lays out a whole line at once and slows down on very
/// long ones, so lines longer than <see cref="MaxLineLength"/> get extra line breaks, placed after a space or
/// punctuation where there is one. <see cref="Original"/> maps a range back to the text without them, so copying
/// gives the exact text.
/// </summary>
internal sealed class DisplayText
{
    public const int MaxLineLength = 16 * 1024;

    /// <summary>How far back from <see cref="MaxLineLength"/> to look for a natural place to break.</summary>
    private const int BreakWindow = 1024;

    private readonly int[] _breaks;

    private DisplayText(string text, int[] breaks)
    {
        Text = text;
        _breaks = breaks;
    }

    /// <summary>The text to show, with a <c>\n</c> added at each break.</summary>
    public string Text { get; }

    public bool HasBreaks => _breaks.Length > 0;

    public static DisplayText Create(string text)
    {
        List<int>? cuts = null;
        var lineStart = 0;
        while (lineStart < text.Length)
        {
            var lineEnd = text.AsSpan(lineStart).IndexOfAny('\r', '\n');
            lineEnd = lineEnd < 0 ? text.Length : lineStart + lineEnd;
            while (lineEnd - lineStart > MaxLineLength)
            {
                var cut = FindCut(text, lineStart);
                (cuts ??= []).Add(cut);
                lineStart = cut;
            }

            lineStart = lineEnd + 1;
        }

        if (cuts is null)
        {
            return new DisplayText(text, []);
        }

        var result = new StringBuilder(text.Length + cuts.Count);
        var breaks = new int[cuts.Count];
        var copied = 0;
        for (var index = 0; index < cuts.Count; index++)
        {
            result.Append(text, copied, cuts[index] - copied);
            breaks[index] = result.Length;
            result.Append('\n');
            copied = cuts[index];
        }

        result.Append(text, copied, text.Length - copied);
        return new DisplayText(result.ToString(), breaks);
    }

    /// <summary>Returns the original text of a range of <see cref="Text"/>, without the added line breaks.</summary>
    public string Original(int start, int length)
    {
        var end = start + length;
        var first = Array.BinarySearch(_breaks, start);
        first = first < 0 ? ~first : first;
        if (first == _breaks.Length || _breaks[first] >= end)
        {
            return Text.Substring(start, length);
        }

        var result = new StringBuilder(length);
        var copied = start;
        for (var index = first; index < _breaks.Length && _breaks[index] < end; index++)
        {
            result.Append(Text, copied, _breaks[index] - copied);
            copied = _breaks[index] + 1;
        }

        result.Append(Text, copied, end - copied);
        return result.ToString();
    }

    /// <summary>
    /// Picks where to break a line that starts at <paramref name="lineStart"/>: after the last space or punctuation
    /// near the length limit, or at the limit itself when there is none, never inside a surrogate pair.
    /// </summary>
    private static int FindCut(string text, int lineStart)
    {
        var limit = lineStart + MaxLineLength;
        for (var cut = limit; cut > limit - BreakWindow; cut--)
        {
            if (text[cut - 1] is ' ' or '\t' or ',' or ';' or '>' or '}' or ']' or ')' or '&')
            {
                return cut;
            }
        }

        return char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit;
    }
}
