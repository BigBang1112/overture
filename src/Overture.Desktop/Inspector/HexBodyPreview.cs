using Overture.Contracts.Captures;

namespace Overture.Desktop.Inspector;

/// <summary>One side's body for the hex view, which reads the bytes from the body file as it scrolls.</summary>
internal sealed class HexBodyPreview(CapturedBody? body, string? unavailable = null)
{
    public CapturedBody? Body => HasBytes ? body : null;

    public bool HasBytes => body is { File: not null, Length: > 0 };

    public string? Note { get; } = body switch
    {
        null => unavailable ?? "No body was captured.",
        { StorageFailed: true } => "Overture couldn't write all of this body to disk, so part of it is missing.",
        { Length: 0, IsComplete: true } => "The body is empty.",
        { Length: 0 } => "Waiting for body bytes.",
        { IsComplete: false } => $"The body is still transferring; this is the {BodyFormatter.FormatSize(body.Length)} received so far.",
        _ => null
    };
}
