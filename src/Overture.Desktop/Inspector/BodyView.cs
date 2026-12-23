using Overture.Contracts.Captures;

namespace Overture.Desktop.Inspector;

/// <summary>
/// One side's body on the Body tab: formatted as JSON, XML, or an image when it is one, else as text, else as hex.
/// </summary>
/// <param name="Note">What the reader should know, such as why the body isn't formatted.</param>
/// <param name="Syntax">The file extension whose grammar highlights <paramref name="Text"/>, such as ".json".</param>
internal sealed record BodyView(
    BodyViewKind Kind,
    string? Note,
    string? Text = null,
    string? Syntax = null,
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

    /// <summary>Nothing, for a body still being read before it is worth saying so.</summary>
    public static BodyView Blank { get; } = new(BodyViewKind.Message, null);

    public static BodyView Message(string text)
    {
        return new BodyView(BodyViewKind.Message, text);
    }

    /// <param name="loading">Whether the body is still being read from disk.</param>
    /// <param name="mediaType">The body's media type, which picks the highlighting for text.</param>
    public static BodyView Choose(
        CapturedBody? body, BodyPreview preview, ImagePreview? image, bool loading, string? mediaType = null)
    {
        if (body is null || body is { Length: 0, IsComplete: true })
        {
            return Message("No body.");
        }

        if (body.Length == 0)
        {
            return Message(BodyFormatter.DescribeIncomplete(body));
        }

        if (loading)
        {
            return Message("Loading…");
        }

        if (preview.Json is not null)
        {
            return new BodyView(BodyViewKind.Json, preview.Note, Text: preview.Json, Syntax: ".json");
        }

        if (preview.Xml is { Formatted: not null } xml)
        {
            return new BodyView(BodyViewKind.Xml, Join(preview.Note, xml.TrailingNote), Xml: xml);
        }

        if (image is not null)
        {
            return new BodyView(BodyViewKind.Image, image.Description, Image: image);
        }

        if (preview.Text is not null)
        {
            return new BodyView(
                BodyViewKind.Text, Join(preview.Note, WhyText(preview, body)), Text: preview.Text, Syntax: SyntaxFor(preview, mediaType));
        }

        // Binary, too large to show as text yet, or in an encoding Overture can't decode. Hex needs no note saying a
        // binary body isn't text, only whether its bytes are all there.
        var hex = new HexBodyPreview(body);
        return hex.HasBytes
            ? new BodyView(BodyViewKind.Hex, preview.IsBinary ? hex.Note : preview.Note, Hex: hex)
            : Message(preview.Note ?? hex.Note ?? "Overture couldn't read this body.");
    }

    private static string? WhyText(BodyPreview preview, CapturedBody body)
    {
        var incomplete = body is { IsComplete: false } or { StorageFailed: true };
        if (preview.Xml is not null)
        {
            return incomplete ? "Incomplete XML." : "Not valid XML.";
        }

        if (preview.LooksLikeJson)
        {
            return incomplete ? "Incomplete JSON." : "Not valid JSON.";
        }

        return null;
    }

    /// <summary>Picks highlighting for a body shown as plain text, from what it was meant to be.</summary>
    private static string? SyntaxFor(BodyPreview preview, string? mediaType)
    {
        if (preview.Xml is not null)
        {
            return ".xml";
        }

        if (preview.LooksLikeJson)
        {
            return ".json";
        }

        return mediaType switch
        {
            "text/html" => ".html",
            "text/css" => ".css",
            "text/javascript" or "application/javascript" or "application/x-javascript" or "application/ecmascript" => ".js",
            "application/yaml" or "application/x-yaml" or "text/yaml" or "text/x-yaml" => ".yaml",
            "application/xml" or "text/xml" or "application/xhtml+xml" => ".xml",
            _ when mediaType?.EndsWith("+xml", StringComparison.Ordinal) == true => ".xml",
            _ => null
        };
    }

    private static string? Join(string? first, string? second)
    {
        return first is null ? second : second is null ? first : $"{first} {second}";
    }
}
