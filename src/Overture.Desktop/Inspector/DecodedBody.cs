namespace Overture.Desktop.Inspector;

/// <summary>A body decoded to text for copying, without the line breaks the text views add.</summary>
/// <param name="Text">The decoded text, or null when the body can't be copied as text.</param>
/// <param name="MediaType">The media type from Content-Type, in lowercase.</param>
/// <param name="Note">Why there is no text, or what to know about the text, such as that it is incomplete.</param>
internal sealed record DecodedBody(string? Text, string? MediaType, string? Note)
{
    public static DecodedBody None { get; } = new(null, null, null);
}
