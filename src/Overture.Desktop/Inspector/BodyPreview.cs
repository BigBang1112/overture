namespace Overture.Desktop.Inspector;

/// <param name="Text">The decoded body text, or null when the body is absent or binary.</param>
/// <param name="Json">The body formatted as indented JSON, when it parsed as JSON.</param>
/// <param name="Note">What the user should know about the preview, such as truncation or decoding.</param>
/// <param name="LooksLikeJson">Whether the body was expected to be JSON, even if it did not parse.</param>
/// <param name="Xml">The XML preview, including any data following the document.</param>
internal sealed record BodyPreview(string? Text, string? Json, string? Note, bool LooksLikeJson, XmlBodyPreview? Xml = null);
