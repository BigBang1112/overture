using System.Buffers;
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
    /// <summary>
    /// Bodies up to this size, before or after decoding, show as text right away; larger ones when the user asks,
    /// since turning hundreds of megabytes into text takes a while and a lot of memory.
    /// </summary>
    public const long AutomaticTextLimit = 64L * 1024 * 1024;

    /// <summary>
    /// Text views stay responsive only with lines of moderate length, so longer lines are broken up for display.
    /// </summary>
    public const int DisplayLineLength = 16 * 1024;

    private static readonly JsonWriterOptions IndentedJson = new()
    {
        Indented = true,
        // Display only: show the text as the server sent it instead of escaping non-ASCII characters.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>Reads a body from disk and prepares it for the text views.</summary>
    /// <param name="force">Shows the body as text even when it is larger than <see cref="AutomaticTextLimit"/>.</param>
    public static async Task<BodyPreview> LoadAsync(
        CapturedBody? body, IReadOnlyList<CapturedHeader> headers, bool force, CancellationToken cancellationToken)
    {
        if (body is null)
        {
            return new BodyPreview(null, null, null, LooksLikeJson: false);
        }

        if (body.Length > AutomaticTextLimit && !force)
        {
            return Deferred($"The body is {FormatSize(body.Length)}.");
        }

        var bytes = await ReadAsync(body, cancellationToken);
        return await Task.Run(() => Format(body, bytes, headers, force), cancellationToken);
    }

    /// <summary>Prepares body bytes, as sent on the wire, for the text views.</summary>
    public static BodyPreview Format(
        CapturedBody? body, byte[] bytes, IReadOnlyList<CapturedHeader> headers, bool force = false)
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
        if (body.StorageFailed)
        {
            notes.Add("Overture couldn't write all of this body to disk, so part of it is missing.");
        }
        else if (!body.IsComplete)
        {
            notes.Add($"The body is still transferring; this is the {FormatSize(bytes.Length)} received so far.");
        }

        var contentEncoding = FindHeader(headers, "Content-Encoding")?.Trim().ToLowerInvariant();
        if (contentEncoding is { Length: > 0 } and not "identity")
        {
            var decoded = Decompress(bytes, contentEncoding, force ? long.MaxValue : AutomaticTextLimit, out var outcome);
            switch (outcome)
            {
                case DecodeOutcome.Unsupported:
                    notes.Add($"The body uses {contentEncoding} encoding, which Overture can't decode.");
                    return new BodyPreview(null, null, Join(notes), LooksLikeJson: false);
                case DecodeOutcome.TooLarge:
                    return Deferred($"The body decodes from {contentEncoding} to more than {FormatSize(AutomaticTextLimit)}.");
                case DecodeOutcome.Partial:
                    notes.Add($"Partly decoded from {contentEncoding}; the rest isn't valid {contentEncoding} data yet.");
                    break;
                default:
                    notes.Add($"Decoded from {contentEncoding}.");
                    break;
            }

            bytes = decoded!;
        }

        MediaTypeHeaderValue.TryParse(FindHeader(headers, "Content-Type"), out var contentType);
        var mediaType = contentType?.MediaType?.ToLowerInvariant();
        var encoding = GetEncoding(contentType?.CharSet);
        var declaredXml = mediaType is "application/xml" or "text/xml" ||
            mediaType?.EndsWith("+xml", StringComparison.Ordinal) == true;
        if (mediaType != "text/html" &&
            XmlBodyFormatter.Inspect(bytes, encoding, declaredXml, hasCharset: contentType?.CharSet is not null) is { } xml)
        {
            var display = BreakLongLines(xml.RawText, out var brokeRaw);
            var formatted = xml.Formatted is null ? null : BreakLongLines(xml.Formatted, out _);
            AddLineNote(notes, brokeRaw);
            return new BodyPreview(display, null, Join(notes), LooksLikeJson: false, Xml: xml with { Formatted = formatted });
        }

        if (!IsText(mediaType, bytes))
        {
            notes.Add($"Binary body ({mediaType ?? "unknown type"}), not shown as text. The Hex tab shows its bytes.");
            return new BodyPreview(null, null, Join(notes), LooksLikeJson: false);
        }

        var text = encoding.GetString(bytes);
        var looksLikeJson = mediaType?.Contains("json", StringComparison.Ordinal) == true ||
            text.TrimStart() is ['{' or '[', ..];
        var json = looksLikeJson ? TryFormatJson(text) : null;
        var displayText = BreakLongLines(text, out var broke);
        AddLineNote(notes, broke);
        return new BodyPreview(displayText, json is null ? null : BreakLongLines(json, out _), Join(notes), looksLikeJson);
    }

    /// <summary>Reads a body from disk and decodes it to text for copying.</summary>
    /// <param name="limit">The largest body, before or after decoding, to turn into text.</param>
    public static async Task<DecodedBody> DecodeAsync(
        CapturedBody? body, IReadOnlyList<CapturedHeader> headers, long limit, CancellationToken cancellationToken)
    {
        if (body is null)
        {
            return DecodedBody.None;
        }

        if (body.Length > limit)
        {
            return new DecodedBody(null, MediaTypeOf(headers), $"The body is {FormatSize(body.Length)}, too large to copy as text.");
        }

        try
        {
            var bytes = await ReadAsync(body, cancellationToken);
            return await Task.Run(() => Decode(body, bytes, headers, limit), cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new DecodedBody(null, MediaTypeOf(headers), "Overture couldn't read this body from disk.");
        }
    }

    /// <summary>Decodes body bytes, as sent on the wire, to text for copying.</summary>
    public static DecodedBody Decode(CapturedBody? body, byte[] bytes, IReadOnlyList<CapturedHeader> headers, long limit)
    {
        if (body is null)
        {
            return DecodedBody.None;
        }

        MediaTypeHeaderValue.TryParse(FindHeader(headers, "Content-Type"), out var contentType);
        var mediaType = contentType?.MediaType?.ToLowerInvariant();
        string? note = null;
        if (body.StorageFailed)
        {
            note = "Part of the body is missing because Overture couldn't write all of it to disk.";
        }
        else if (!body.IsComplete)
        {
            note = $"The body was still transferring; this is the {FormatSize(bytes.Length)} received so far.";
        }

        if (bytes.Length == 0)
        {
            return new DecodedBody(string.Empty, mediaType, note);
        }

        var contentEncoding = FindHeader(headers, "Content-Encoding")?.Trim().ToLowerInvariant();
        if (contentEncoding is { Length: > 0 } and not "identity")
        {
            var decoded = Decompress(bytes, contentEncoding, limit, out var outcome);
            switch (outcome)
            {
                case DecodeOutcome.Unsupported:
                    return new DecodedBody(null, mediaType, $"The body uses {contentEncoding} encoding, which Overture can't decode.");
                case DecodeOutcome.TooLarge:
                    return new DecodedBody(
                        null, mediaType, $"The body decodes from {contentEncoding} to more than {FormatSize(limit)}, too large to copy as text.");
                case DecodeOutcome.Partial:
                    note ??= $"Only part of the body could be decoded from {contentEncoding}.";
                    break;
            }

            bytes = decoded!;
        }

        if (!IsText(mediaType, bytes))
        {
            return new DecodedBody(null, mediaType, $"The body is binary ({mediaType ?? "unknown type"}, {FormatSize(bytes.Length)}).");
        }

        return new DecodedBody(GetEncoding(contentType?.CharSet).GetString(bytes), mediaType, note);
    }

    /// <summary>
    /// Breaks lines longer than <see cref="DisplayLineLength"/> into pieces for display. Returns the same string
    /// when no line is that long.
    /// </summary>
    public static string BreakLongLines(string text, out bool broke)
    {
        broke = false;
        var lineStart = 0;
        StringBuilder? result = null;
        var copied = 0;
        for (var index = 0; index <= text.Length; index++)
        {
            if (index < text.Length && text[index] != '\n')
            {
                if (index - lineStart < DisplayLineLength)
                {
                    continue;
                }

                result ??= new StringBuilder(text.Length + (text.Length / DisplayLineLength) + 16);
                result.Append(text, copied, index - copied).Append('\n');
                copied = index;
                lineStart = index;
                broke = true;
                continue;
            }

            lineStart = index + 1;
        }

        return result is null ? text : result.Append(text, copied, text.Length - copied).ToString();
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

    private static string? MediaTypeOf(IReadOnlyList<CapturedHeader> headers)
    {
        return MediaTypeHeaderValue.TryParse(FindHeader(headers, "Content-Type"), out var contentType)
            ? contentType.MediaType?.ToLowerInvariant()
            : null;
    }

    private static string? Join(List<string> notes)
    {
        return notes.Count == 0 ? null : string.Join(" ", notes);
    }

    private static BodyPreview Deferred(string reason)
    {
        return new BodyPreview(
            null, null, $"{reason} Large bodies show as text when you ask, because that takes a while.",
            LooksLikeJson: false, IsDeferred: true);
    }

    private static void AddLineNote(List<string> notes, bool broke)
    {
        if (broke)
        {
            notes.Add(string.Create(
                CultureInfo.CurrentCulture,
                $"Lines longer than {DisplayLineLength:N0} characters are broken up here so the view stays responsive; the Hex tab shows the exact bytes."));
        }
    }

    private static async Task<byte[]> ReadAsync(CapturedBody body, CancellationToken cancellationToken)
    {
        await using var file = body.OpenRead();
        if (file is null)
        {
            return [];
        }

        var bytes = new byte[Math.Min(body.Length, Math.Max(0, file.Length))];
        await file.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, cancellationToken);
        return bytes;
    }

    private static byte[]? Decompress(byte[] compressed, string contentEncoding, long limit, out DecodeOutcome outcome)
    {
        outcome = DecodeOutcome.Unsupported;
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
        var buffer = new byte[64 * 1024];
        try
        {
            while (true)
            {
                var read = decoder.Read(buffer);
                if (read == 0)
                {
                    outcome = DecodeOutcome.Complete;
                    break;
                }

                if (output.Length + read > limit)
                {
                    outcome = DecodeOutcome.TooLarge;
                    return null;
                }

                output.Write(buffer, 0, read);
            }
        }
        catch (InvalidDataException)
        {
            // A body still transferring, or a damaged one, ends mid-stream; keep what decoded.
            outcome = DecodeOutcome.Partial;
        }

        if (output.Length == 0 && outcome != DecodeOutcome.Complete)
        {
            outcome = DecodeOutcome.Unsupported;
            return null;
        }

        return output.ToArray();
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
            var output = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(output, IndentedJson))
            {
                document.RootElement.WriteTo(writer);
            }

            return Encoding.UTF8.GetString(output.WrittenSpan);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
