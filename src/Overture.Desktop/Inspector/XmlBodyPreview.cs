namespace Overture.Desktop.Inspector;

internal sealed record XmlBodyPreview(
    string RawText, string? Formatted, string? TrailingData = null, bool TrailingDataIsHex = false)
{
    public bool HasTrailingData => TrailingData is not null;

    public string TrailingLabel => TrailingDataIsHex ? "Trailing data (hex)" : "Trailing data";
}
