namespace Overture.Desktop.Inspector;

/// <summary>A body prepared for the text views.</summary>
/// <param name="Text">The body as text, with very long lines broken up for display.</param>
/// <param name="Json">The body as indented JSON, when it is JSON.</param>
/// <param name="Note">What the reader should know about how the body is shown.</param>
/// <param name="LooksLikeJson">Whether the body claims or appears to be JSON.</param>
/// <param name="Xml">The body as XML, when it is XML.</param>
/// <param name="IsDeferred">Whether the body is too large to show as text without being asked.</param>
/// <param name="IsBinary">Whether the body isn't text.</param>
internal sealed record BodyPreview(
    string? Text,
    string? Json,
    string? Note,
    bool LooksLikeJson,
    XmlBodyPreview? Xml = null,
    bool IsDeferred = false,
    bool IsBinary = false);
