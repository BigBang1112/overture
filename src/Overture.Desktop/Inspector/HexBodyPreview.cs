using Overture.Contracts.Captures;

namespace Overture.Desktop.Inspector;

internal sealed class HexBodyPreview(CapturedBody? body, string? unavailable = null)
{
    public bool HasBytes => body is { Preview.Length: > 0 };

    public string? CompactDump => field ??= Format(HexDump.CompactRowWidth);

    public string? WideDump => field ??= Format(HexDump.WideRowWidth);

    public string? Note { get; } = body switch
    {
        null => unavailable ?? "No body was captured.",
        { IsTruncated: true } => $"Showing the first {BodyFormatter.FormatSize(body.Preview.Length)} of " +
            $"{BodyFormatter.FormatSize(body.Length)}{(body.IsComplete ? "." : " received so far.")}",
        { Length: 0, IsComplete: true } => "The body is empty.",
        { Length: 0 } => "Waiting for body bytes.",
        { IsComplete: false } => "The body is still transferring.",
        _ => null
    };

    private string? Format(int bytesPerRow)
    {
        return body is { Preview.Length: > 0 } ? HexDump.Format(body.Preview, bytesPerRow) : null;
    }
}
