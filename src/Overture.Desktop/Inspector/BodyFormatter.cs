using System.Globalization;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Overture.Contracts.Captures;

namespace Overture.Desktop.Inspector;

internal static class BodyFormatter
{
    private const int MaxDecodedBytes = 1024 * 1024;
    private static readonly JsonSerializerOptions IndentedJson = new()
    {
        WriteIndented = true,
        // Display only: show the text as the server sent it instead of escaping non-ASCII characters.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static BodyPreview Format(CapturedBody? body, IReadOnlyList<CapturedHeader> headers)
    {
        if (body is null)
        {
            return new BodyPreview(null, null, null, LooksLikeJson: false);
        }

        if (body.Length == 0)
        {
            return new BodyPreview(
                string.Empty, null, body.IsComplete ? null : "Waiting for the body.", LooksLikeJson: false);
        }

        var notes = new List<string>();
        if (body.IsTruncated)
        {
            var soFar = body.IsComplete ? string.Empty : " received so far";
            notes.Add($"Showing the first {FormatSize(body.Preview.Length)} of {FormatSize(body.Length)}{soFar}.");
        }
        else if (!body.IsComplete)
        {
            notes.Add("The body is still transferring.");
        }

        var bytes = body.Preview;
        var contentEncoding = FindHeader(headers, "Content-Encoding")?.Trim().ToLowerInvariant();
        if (contentEncoding is { Length: > 0 } and not "identity")
        {
            if (Decompress(bytes, contentEncoding, out var complete) is not { } decoded)
            {
                notes.Add($"The body uses {contentEncoding} encoding, which Overture can't decode.");
                return new BodyPreview(null, null, Join(notes), LooksLikeJson: false);
            }

            bytes = decoded;
            notes.Add(complete ? $"Decoded from {contentEncoding}." : $"Partly decoded from {contentEncoding}.");
        }

        MediaTypeHeaderValue.TryParse(FindHeader(headers, "Content-Type"), out var contentType);
        var mediaType = contentType?.MediaType?.ToLowerInvariant();
        var encoding = GetEncoding(contentType?.CharSet);
        var declaredXml = mediaType is "application/xml" or "text/xml" ||
            mediaType?.EndsWith("+xml", StringComparison.Ordinal) == true;
        if (mediaType != "text/html" &&
            XmlBodyFormatter.Inspect(bytes, encoding, declaredXml, hasCharset: contentType?.CharSet is not null) is { } xml)
        {
            return new BodyPreview(xml.RawText, null, Join(notes), LooksLikeJson: false, Xml: xml);
        }

        if (!IsText(mediaType, bytes))
        {
            notes.Add($"Binary body ({mediaType ?? "unknown type"}), not shown as text.");
            return new BodyPreview(null, null, Join(notes), LooksLikeJson: false);
        }

        var text = encoding.GetString(bytes);
        var looksLikeJson = mediaType?.Contains("json", StringComparison.Ordinal) == true ||
            text.TrimStart() is ['{' or '[', ..];
        var json = looksLikeJson ? TryFormatJson(text) : null;
        return new BodyPreview(text, json, Join(notes), looksLikeJson);
    }

    public static string FormatSize(long bytes)
    {
        return bytes switch
        {
            < 1024 => string.Create(CultureInfo.CurrentCulture, $"{bytes} B"),
            < 1024 * 1024 => string.Create(CultureInfo.CurrentCulture, $"{bytes / 1024.0:0.#} KB"),
            _ => string.Create(CultureInfo.CurrentCulture, $"{bytes / (1024.0 * 1024):0.#} MB")
        };
    }

    public static string? FindHeader(IReadOnlyList<CapturedHeader> headers, string name)
    {
        foreach (var header in headers)
        {
            if (string.Equals(header.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return header.Value;
            }
        }

        return null;
    }

    private static string? Join(List<string> notes)
    {
        return notes.Count == 0 ? null : string.Join(" ", notes);
    }

    private static byte[]? Decompress(byte[] compressed, string contentEncoding, out bool complete)
    {
        complete = false;
        using var input = new MemoryStream(compressed);
        using Stream? decoder = contentEncoding switch
        {
            "gzip" or "x-gzip" => new GZipStream(input, CompressionMode.Decompress),
            "deflate" => new ZLibStream(input, CompressionMode.Decompress),
            "br" => new BrotliStream(input, CompressionMode.Decompress),
            _ => null
        };

        if (decoder is null)
        {
            return null;
        }

        using var output = new MemoryStream();
        var buffer = new byte[16 * 1024];
        try
        {
            while (output.Length < MaxDecodedBytes)
            {
                var read = decoder.Read(buffer);
                if (read == 0)
                {
                    complete = true;
                    break;
                }

                output.Write(buffer, 0, (int)Math.Min(read, MaxDecodedBytes - output.Length));
            }
        }
        catch (InvalidDataException)
        {
            // A truncated preview ends mid-stream; keep what decoded.
        }

        return output.Length == 0 && !complete ? null : output.ToArray();
    }

    private static bool IsText(string? mediaType, byte[] bytes)
    {
        if (mediaType is not null)
        {
            if (mediaType.StartsWith("text/", StringComparison.Ordinal) ||
                mediaType.EndsWith("+json", StringComparison.Ordinal) ||
                mediaType.EndsWith("+xml", StringComparison.Ordinal) ||
                mediaType is "application/json" or "application/xml" or "application/javascript" or
                    "application/x-www-form-urlencoded" or "application/graphql" or "application/x-ndjson")
            {
                return true;
            }

            if (mediaType.StartsWith("image/", StringComparison.Ordinal) ||
                mediaType.StartsWith("audio/", StringComparison.Ordinal) ||
                mediaType.StartsWith("video/", StringComparison.Ordinal) ||
                mediaType.StartsWith("font/", StringComparison.Ordinal) ||
                mediaType is "application/octet-stream" or "application/zip" or "application/pdf")
            {
                return false;
            }
        }

        // Unknown types: treat as text when the start contains no NUL bytes.
        return !bytes.AsSpan(0, Math.Min(bytes.Length, 1024)).Contains((byte)0);
    }

    private static Encoding GetEncoding(string? charset)
    {
        if (charset is { Length: > 0 })
        {
            try
            {
                return Encoding.GetEncoding(charset.Trim('"'));
            }
            catch (ArgumentException)
            {
            }
        }

        return Encoding.UTF8;
    }

    private static string? TryFormatJson(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            return JsonSerializer.Serialize(document.RootElement, IndentedJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
