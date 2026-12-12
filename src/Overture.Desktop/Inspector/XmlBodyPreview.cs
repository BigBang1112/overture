namespace Overture.Desktop.Inspector;

internal sealed record XmlBodyPreview(
    string RawText, string? Formatted, string? TrailingData = null,
    ReadOnlyMemory<byte> TrailingBytes = default, int TrailingOffset = 0)
{
    public bool HasTrailingData => TrailingData is not null || HasTrailingBytes;

    public bool HasTrailingBytes => !TrailingBytes.IsEmpty;

    public string TrailingLabel => HasTrailingBytes ? "Trailing data (hex)" : "Trailing data";
}
