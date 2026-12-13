using System.Globalization;
using Avalonia.Media.Imaging;
using Overture.Contracts.Captures;

namespace Overture.Desktop.Inspector;

/// <summary>An image body, decoded for the Body tab.</summary>
/// <param name="Description">The format and size in pixels, such as "PNG image, 300 × 200 pixels".</param>
internal sealed record ImagePreview(Bitmap Bitmap, string Description)
{
    /// <summary>Larger images show as hex, so selecting a request never decodes a huge picture.</summary>
    public const long SizeLimit = 16L * 1024 * 1024;

    private static readonly Dictionary<string, string> Formats = new(StringComparer.Ordinal)
    {
        ["image/png"] = "PNG",
        ["image/jpeg"] = "JPEG",
        ["image/gif"] = "GIF",
        ["image/webp"] = "WebP",
        ["image/bmp"] = "BMP",
        ["image/x-icon"] = "Icon",
        ["image/vnd.microsoft.icon"] = "Icon"
    };

    /// <summary>
    /// Decodes a complete image body; null when the body isn't an image Overture can show, such as one still
    /// transferring, content-encoded, too large, or not decodable.
    /// </summary>
    public static async Task<ImagePreview?> LoadAsync(
        CapturedBody? body, IReadOnlyList<CapturedHeader> headers, CancellationToken cancellationToken)
    {
        var mediaType = BodyFormatter.MediaTypeOf(headers);
        if (body is not { IsComplete: true, StorageFailed: false, Length: > 0 and <= SizeLimit } ||
            mediaType is null || !Formats.TryGetValue(mediaType, out var format) ||
            BodyFormatter.FindHeader(headers, "Content-Encoding")?.Trim() is { Length: > 0 } and not "identity")
        {
            return null;
        }

        try
        {
            await using var file = body.OpenRead();
            if (file is null)
            {
                return null;
            }

            using var bytes = new MemoryStream();
            await file.CopyToAsync(bytes, cancellationToken);
            bytes.Position = 0;
            var bitmap = await Task.Run(() => new Bitmap(bytes), cancellationToken);
            var size = bitmap.PixelSize;
            return new ImagePreview(
                bitmap,
                string.Create(CultureInfo.CurrentCulture, $"{format} image, {size.Width} × {size.Height} pixels"));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Not a valid image, despite its type: the Body tab shows its bytes instead.
            return null;
        }
    }
}
