using Overture.Contracts.Captures;

namespace Overture.Desktop.Inspector;

/// <summary>One side's body for the hex view, which reads the bytes from the body file as it scrolls.</summary>
internal sealed class HexBodyPreview(CapturedBody? body)
{
    public CapturedBody? Body => HasBytes ? body : null;

    public bool HasBytes => body is { File: not null, Length: > 0 };

    public string? Note { get; } = body switch
    {
        null => "No body.",
        { StorageFailed: true } => "Overture couldn't write all of this body to disk, so part of it is missing.",
        { Length: 0, IsComplete: true } => "Empty body.",
        { Length: 0 } => "Waiting for the body.",
        { IsComplete: false } => $"Still transferring; {BodyFormatter.FormatSize(body.Length)} so far.",
        _ => null
    };
}
