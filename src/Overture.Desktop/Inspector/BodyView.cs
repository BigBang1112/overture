using Overture.Contracts.Captures;

namespace Overture.Desktop.Inspector;

/// <summary>
/// One side's body on the Body tab: formatted as JSON, XML, or an image when it is one, else as text, else as hex.
/// </summary>
/// <param name="Note">What the reader should know, such as why the body isn't formatted.</param>
internal sealed record BodyView(
    BodyViewKind Kind,
    string? Note,
    string? Text = null,
    XmlBodyPreview? Xml = null,
    ImagePreview? Image = null,
    HexBodyPreview? Hex = null)
{
    public bool ShowsText => Kind is BodyViewKind.Json or BodyViewKind.Text;

    public bool ShowsXml => Kind == BodyViewKind.Xml;

    public bool ShowsImage => Kind == BodyViewKind.Image;

    public bool ShowsHex => Kind == BodyViewKind.Hex;

    /// <summary>Whether the view needs room, unlike a one-line message.</summary>
    public bool FillsSpace => Kind != BodyViewKind.Message;

    public static BodyView Message(string text)
    {
        return new BodyView(BodyViewKind.Message, text);
    }

    /// <param name="side">"request" or "response", for messages.</param>
    /// <param name="loading">Whether the body is still being read from disk.</param>
    public static BodyView Choose(string side, CapturedBody? body, BodyPreview preview, ImagePreview? image, bool loading)
    {
        if (body is null)
        {
            return Message($"The {side} has no body.");
        }

        if (body.Length == 0)
        {
            return Message(body.IsComplete ? $"The {side} body is empty." : "Waiting for the body.");
        }

        if (loading)
        {
            return Message("Loading the body…");
        }

        if (preview.Json is { } json)
        {
            return new BodyView(BodyViewKind.Json, preview.Note, Text: json);
        }

        if (preview.Xml is { Formatted: not null } xml)
        {
            return new BodyView(BodyViewKind.Xml, preview.Note, Xml: xml);
        }

        if (image is not null)
        {
            return new BodyView(BodyViewKind.Image, image.Description, Image: image);
        }

        if (preview.Text is { } text)
        {
            return new BodyView(BodyViewKind.Text, Join(preview.Note, WhyText(preview, body)), Text: text);
        }

        // Binary, too large to show as text yet, or in an encoding Overture can't decode.
        var hex = new HexBodyPreview(body);
        return hex.HasBytes
            ? new BodyView(BodyViewKind.Hex, preview.Note, Hex: hex)
            : Message(preview.Note ?? hex.Note ?? "Overture couldn't read this body.");
    }

    private static string? WhyText(BodyPreview preview, CapturedBody body)
    {
        var incomplete = body is { IsComplete: false } or { StorageFailed: true };
        if (preview.Xml is not null)
        {
            return incomplete
                ? "The XML isn't complete yet, so it's shown as text."
                : "The XML couldn't be formatted, so it's shown as text.";
        }

        if (preview.LooksLikeJson)
        {
            return incomplete
                ? "The JSON isn't complete yet, so it's shown as text."
                : "The body isn't valid JSON, so it's shown as text.";
        }

        return null;
    }

    private static string? Join(string? first, string? second)
    {
        return first is null ? second : second is null ? first : $"{first} {second}";
    }
}
