using System.Globalization;

namespace Overture.Desktop.Rules;

/// <summary>Compares two scripts line by line, keeping a few unchanged lines around each change.</summary>
internal static class LineDiff
{
    /// <summary>Past this many cells in the comparison table, the diff shows every old line removed and every new one added.</summary>
    private const long MaxCells = 16_000_000;

    public static IReadOnlyList<DiffLine> Compare(string before, string after, int context = 3)
    {
        return Collapse(Lines(Split(before), Split(after)), context);
    }

    private static string[] Split(string text)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        // A final line break doesn't start another line.
        return lines.Length > 1 && lines[^1].Length == 0 ? lines[..^1] : lines;
    }

    private static List<DiffLine> Lines(string[] before, string[] after)
    {
        var start = 0;
        while (start < before.Length && start < after.Length && before[start] == after[start])
        {
            start++;
        }

        var end = 0;
        while (end < before.Length - start && end < after.Length - start &&
            before[before.Length - 1 - end] == after[after.Length - 1 - end])
        {
            end++;
        }

        var lines = new List<DiffLine>();
        lines.AddRange(before[..start].Select(line => new DiffLine(DiffLineKind.Same, line)));
        var removed = before[start..(before.Length - end)];
        var added = after[start..(after.Length - end)];
        if ((long)removed.Length * added.Length > MaxCells)
        {
            lines.AddRange(removed.Select(line => new DiffLine(DiffLineKind.Removed, line)));
            lines.AddRange(added.Select(line => new DiffLine(DiffLineKind.Added, line)));
        }
        else
        {
            lines.AddRange(Middle(removed, added));
        }

        lines.AddRange(before[(before.Length - end)..].Select(line => new DiffLine(DiffLineKind.Same, line)));
        return lines;
    }

    /// <summary>The changed middle, from the longest common subsequence of its lines.</summary>
    private static List<DiffLine> Middle(string[] before, string[] after)
    {
        // common[i, j] is the length of the longest common subsequence of before[i..] and after[j..].
        var common = new int[before.Length + 1, after.Length + 1];
        for (var i = before.Length - 1; i >= 0; i--)
        {
            for (var j = after.Length - 1; j >= 0; j--)
            {
                common[i, j] = before[i] == after[j]
                    ? common[i + 1, j + 1] + 1
                    : Math.Max(common[i + 1, j], common[i, j + 1]);
            }
        }

        var lines = new List<DiffLine>();
        var x = 0;
        var y = 0;
        while (x < before.Length || y < after.Length)
        {
            if (x < before.Length && y < after.Length && before[x] == after[y])
            {
                lines.Add(new DiffLine(DiffLineKind.Same, before[x]));
                x++;
                y++;
            }
            else if (y < after.Length && (x == before.Length || common[x, y + 1] >= common[x + 1, y]))
            {
                lines.Add(new DiffLine(DiffLineKind.Added, after[y]));
                y++;
            }
            else
            {
                lines.Add(new DiffLine(DiffLineKind.Removed, before[x]));
                x++;
            }
        }

        // Removals read better before the additions that replace them.
        for (var index = 1; index < lines.Count; index++)
        {
            var moving = index;
            while (moving > 0 && lines[moving].Kind == DiffLineKind.Removed && lines[moving - 1].Kind == DiffLineKind.Added)
            {
                (lines[moving - 1], lines[moving]) = (lines[moving], lines[moving - 1]);
                moving--;
            }
        }

        return lines;
    }

    private static List<DiffLine> Collapse(List<DiffLine> lines, int context)
    {
        var collapsed = new List<DiffLine>();
        var index = 0;
        while (index < lines.Count)
        {
            if (lines[index].Kind != DiffLineKind.Same)
            {
                collapsed.Add(lines[index++]);
                continue;
            }

            var runEnd = index;
            while (runEnd < lines.Count && lines[runEnd].Kind == DiffLineKind.Same)
            {
                runEnd++;
            }

            // Keep context after the change before the run and before the change after it.
            var keepBefore = index == 0 ? 0 : context;
            var keepAfter = runEnd == lines.Count ? 0 : context;
            var skipped = runEnd - index - keepBefore - keepAfter;
            if (skipped > 1)
            {
                collapsed.AddRange(lines.Skip(index).Take(keepBefore));
                collapsed.Add(new DiffLine(
                    DiffLineKind.Skipped, string.Create(CultureInfo.InvariantCulture, $"⋯ {skipped} unchanged lines")));
                collapsed.AddRange(lines.Skip(runEnd - keepAfter).Take(keepAfter));
            }
            else
            {
                collapsed.AddRange(lines.Skip(index).Take(runEnd - index));
            }

            index = runEnd;
        }

        return collapsed;
    }
}
