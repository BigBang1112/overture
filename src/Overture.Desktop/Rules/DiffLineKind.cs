namespace Overture.Desktop.Rules;

internal enum DiffLineKind
{
    Same,
    Added,
    Removed,

    /// <summary>Stands for unchanged lines left out between changes.</summary>
    Skipped
}
