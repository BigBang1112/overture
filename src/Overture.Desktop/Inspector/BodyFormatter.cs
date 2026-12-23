using System.Buffers;
using System.Globalization;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Overture.Contracts.Captures;
using ZstdSharp;

namespace Overture.Desktop.Inspector;

internal static class BodyFormatter
{
    /// <summary>
    /// Bodies up to this size, before or after decoding, show as text right away; larger ones when the user asks,
    /// since turning hundreds of megabytes into text takes a while and a lot of memory.
    /// </summary>
    public const long AutomaticTextLimit = 64L * 1024 * 1024;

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
            return Deferred($"Large body ({FormatSize(body.Length)}), not shown as text.");
        }

        var bytes = await ReadAsync(body, cancellationToken);
        return await Task.Run(() => Format(body, bytes, headers, force), cancellationToken);
    }

    /// <summary>Says whether the rest of an incomplete body is still to come.</summary>
    public static string DescribeIncomplete(CapturedBody body)
    {
        return body switch
        {
            { IsInterrupted: true, Length: 0 } => "The request ended before any of the body arrived.",
            { IsInterrupted: true } => $"Incomplete, the request ended after {FormatSize(body.Length)} of the body.",
            { Length: 0 } => "Waiting for the body.",
            _ => $"Still transferring, {FormatSize(body.Length)} so far."
        };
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
                string.Empty, null, body.IsComplete ? null : DescribeIncomplete(body), LooksLikeJson: false);
        }

        var notes = new List<string>();
        if (body.StorageFailed)
        {
            notes.Add("Overture couldn't write all of this body to disk, so part of it is missing.");
        }
        else if (!body.IsComplete)
        {
            notes.Add(DescribeIncomplete(body));
        }

        var contentEncoding = FindHeader(headers, "Content-Encoding")?.Trim().ToLowerInvariant();
        if (contentEncoding is { Length: > 0 } and not "identity")
        {
            var decoded = Decompress(bytes, contentEncoding, force ? long.MaxValue : AutomaticTextLimit, out var outcome);
            switch (outcome)
            {
                case DecodeOutcome.Unsupported:
                    notes.Add($"Overture can't decode {contentEncoding}.");
                    return new BodyPreview(null, null, Join(notes), LooksLikeJson: false);
                case DecodeOutcome.TooLarge:
                    return Deferred($"Decodes to more than {FormatSize(AutomaticTextLimit)}, not shown as text.");
                case DecodeOutcome.Partial:
                    notes.Add($"Only partly decoded from {contentEncoding}.");
                    break;
                default:
                    break;
            }

            bytes = decoded!;
        }

        MediaTypeHeaderValue.TryParse(FindHeader(headers, "Content-Type"), out var contentType);
        var mediaType = contentType?.MediaType?.ToLowerInvariant();
        var encoding = GetEncoding(contentType?.CharSet);
        var declaredXml = mediaType is "application/xml" or "text/xml" ||
            mediaType?.EndsWith("+xml", StringComparison.Ordinal) == true;
        var xml = mediaType != "text/html"
            ? XmlBodyFormatter.Inspect(bytes, encoding, declaredXml, hasCharset: contentType?.CharSet is not null)
            : null;
        if (xml is not null)
        {
            return new BodyPreview(xml.RawText, null, Join(notes), LooksLikeJson: false, Xml: xml);
        }

        if (!IsText(mediaType, bytes))
        {
            notes.Add($"Binary body ({mediaType ?? "unknown type"}), not shown as text.");
            return new BodyPreview(null, null, Join(notes), LooksLikeJson: false, IsBinary: true);
        }

        var text = encoding.GetString(bytes);
        var looksLikeJson = mediaType?.Contains("json", StringComparison.Ordinal) == true ||
            text.TrimStart() is ['{' or '[', ..];
        var json = looksLikeJson ? TryFormatJson(text) : null;
        return new BodyPreview(text, json, Join(notes), looksLikeJson);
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
            note = body.IsInterrupted
                ? DescribeIncomplete(body)
                : $"The body was still transferring. This is the {FormatSize(bytes.Length)} received so far.";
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

    public static string? MediaTypeOf(IReadOnlyList<CapturedHeader> headers)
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
        return new BodyPreview(null, null, reason, LooksLikeJson: false, IsDeferred: true);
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
            "zstd" => new DecompressionStream(input),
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
        catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException or ZstdException)
        {
            // A body still transferring, or a damaged one, ends mid-stream; keep what decoded. The zstd decoder
            // reports a cut-off body as the end of the stream and damaged data as its own exception.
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
