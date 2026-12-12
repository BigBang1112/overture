using Overture.Contracts.Captures;

namespace Overture.Desktop.Inspector;

internal sealed class HexBodyPreview(CapturedBody? body, string? unavailable = null)
{
    public ReadOnlyMemory<byte> Bytes => body?.Preview ?? [];

    public bool HasBytes => !Bytes.IsEmpty;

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
}
