namespace Overture.Desktop.Sharing;

/// <summary>A body after redaction, cut to the length that is shared.</summary>
/// <param name="Text">The redacted text, or null when the body has no text to share.</param>
/// <param name="IsTruncated">Whether the text stops before the end of the body.</param>
/// <param name="Note">Why there is no text, or what to know about it, such as that the body was incomplete.</param>
internal sealed record RedactedBody(string? Text, bool IsTruncated, string? Note);
