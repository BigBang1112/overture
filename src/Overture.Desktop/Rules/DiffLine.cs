namespace Overture.Desktop.Rules;

/// <summary>One line of a diff, as the review dialog shows it.</summary>
internal sealed record DiffLine(DiffLineKind Kind, string Text)
{
    public string Display => Kind switch
    {
        DiffLineKind.Added => "+ " + Text,
        DiffLineKind.Removed => "- " + Text,
        DiffLineKind.Skipped => Text,
        _ => "  " + Text
    };

    public bool IsAdded => Kind == DiffLineKind.Added;

    public bool IsRemoved => Kind == DiffLineKind.Removed;

    public bool IsSkipped => Kind == DiffLineKind.Skipped;
}
