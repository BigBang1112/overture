using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Overture.Contracts.Captures;
using Overture.Desktop.Inspector;

namespace Overture.Desktop.Sharing;

/// <summary>
/// Redacted captures ready to save in the HTTP Archive (HAR) 1.2 format, which browser developer tools and other HTTP
/// tools open. Only redacted text is written: bodies that can't be checked for secrets are left out, and each entry's
/// comment says why.
/// </summary>
internal sealed class HarFile(
    IReadOnlyList<(CapturedExchange Capture, RedactedCapture Redacted)> entries, RedactionReport report, int tunnelsLeftOut)
{
    /// <summary>The HTTP version written for every message: the proxy speaks HTTP/1.x and doesn't record which.</summary>
    private const string HttpVersion = "HTTP/1.1";

    private static readonly JsonWriterOptions Options = new()
    {
        Indented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>The captures to write, oldest first, with what redaction left of them.</summary>
    public IReadOnlyList<(CapturedExchange Capture, RedactedCapture Redacted)> Entries { get; } = entries;

    /// <summary>What redaction replaced, across all the entries.</summary>
    public RedactionReport Report { get; } = report;

    /// <summary>Selected tunnels, which have no HTTP messages to write.</summary>
    public int TunnelsLeftOut { get; } = tunnelsLeftOut;

    /// <summary>Bodies with content but no text to write, such as images, which redaction can't check.</summary>
    public int BodiesLeftOut { get; } = entries.Sum(entry =>
        (IsLeftOut(entry.Capture.RequestBody, entry.Redacted.RequestBody) ? 1 : 0) +
        (IsLeftOut(entry.Capture.ResponseBody, entry.Redacted.ResponseBody) ? 1 : 0));

    /// <summary>Reads and redacts the captures' bodies. Tunnels are counted and left out.</summary>
    public static async Task<HarFile> PrepareAsync(
        IReadOnlyList<CapturedExchange> captures, Redactor redactor, CancellationToken cancellationToken)
    {
        var report = new RedactionReport();
        var entries = new List<(CapturedExchange, RedactedCapture)>(captures.Count);
        var tunnels = 0;
        foreach (var capture in captures.OrderBy(capture => capture.StartedAt))
        {
            if (capture.Kind == CaptureKind.Tunnel)
            {
                tunnels++;
                continue;
            }

            var request = await BodyFormatter.DecodeAsync(
                capture.RequestBody, capture.RequestHeaders, BodyFormatter.AutomaticTextLimit, cancellationToken);
            var response = await BodyFormatter.DecodeAsync(
                capture.ResponseBody, capture.ResponseHeaders, BodyFormatter.AutomaticTextLimit, cancellationToken);

            // Bodies are written whole: the decoding limit already bounds them.
            var redacted = await Task.Run(
                () => redactor.Redact(capture, request, response, int.MaxValue, report), cancellationToken);
            entries.Add((capture, redacted));
        }

        return new HarFile(entries, report, tunnels);
    }

    public async Task WriteAsync(Stream stream, CancellationToken cancellationToken)
    {
        await using var writer = new Utf8JsonWriter(stream, Options);
        writer.WriteStartObject();
        writer.WriteStartObject("log");
        writer.WriteString("version", "1.2");
        writer.WriteStartObject("creator");
        writer.WriteString("name", "Overture");
        writer.WriteString("version", CreatorVersion());
        writer.WriteEndObject();
        writer.WriteStartArray("entries");
        foreach (var (capture, redacted) in Entries)
        {
            WriteEntry(writer, capture, redacted);
            await writer.FlushAsync(cancellationToken);
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.WriteEndObject();
        await writer.FlushAsync(cancellationToken);
    }

    private static bool IsLeftOut(CapturedBody? body, RedactedBody redacted)
    {
        return body is { Length: > 0 } && redacted.Text is null;
    }

    private static string CreatorVersion()
    {
        var version = typeof(HarFile).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return version?.Split('+')[0] ?? string.Empty;
    }

    private static void WriteEntry(Utf8JsonWriter writer, CapturedExchange capture, RedactedCapture redacted)
    {
        var timings = capture.Timings;
        var connect = timings.ConnectionReused || timings.ConnectMilliseconds is null
            ? -1
            : timings.ConnectMilliseconds.Value + (timings.TlsHandshakeMilliseconds ?? 0);
        var ssl = timings.ConnectionReused ? -1 : timings.TlsHandshakeMilliseconds ?? -1;
        var beforeSending = Math.Max(connect, 0);

        // The proxy times the first response byte and the whole exchange from the start, connection included.
        var wait = timings.TimeToFirstByteMilliseconds ?? timings.TotalMilliseconds ?? beforeSending;
        wait = Math.Max(wait - beforeSending, 0);
        var receive = timings.DownloadMilliseconds ?? 0;

        writer.WriteStartObject();
        writer.WriteString("startedDateTime", capture.StartedAt.ToString("o", CultureInfo.InvariantCulture));
        writer.WriteNumber("time", Round(beforeSending + wait + receive));
        WriteRequest(writer, capture, redacted);
        WriteResponse(writer, capture, redacted);
        writer.WriteStartObject("cache");
        writer.WriteEndObject();
        writer.WriteStartObject("timings");
        writer.WriteNumber("blocked", -1);
        writer.WriteNumber("dns", -1);
        writer.WriteNumber("connect", Round(connect));
        writer.WriteNumber("ssl", Round(ssl));
        writer.WriteNumber("send", 0);
        writer.WriteNumber("wait", Round(wait));
        writer.WriteNumber("receive", Round(receive));
        writer.WriteEndObject();
        var comment = EntryComment(capture, redacted);
        if (comment is not null)
        {
            writer.WriteString("comment", comment);
        }

        writer.WriteEndObject();
    }

    private static void WriteRequest(Utf8JsonWriter writer, CapturedExchange capture, RedactedCapture redacted)
    {
        writer.WriteStartObject("request");
        writer.WriteString("method", capture.Method);
        writer.WriteString("url", redacted.Url);
        writer.WriteString("httpVersion", HttpVersion);
        writer.WriteStartArray("cookies");
        foreach (var header in redacted.RequestHeaders)
        {
            if (string.Equals(header.Name, "Cookie", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var cookie in header.Value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    WriteCookie(writer, cookie);
                }
            }
        }

        writer.WriteEndArray();
        WriteHeaders(writer, redacted.RequestHeaders);
        writer.WriteStartArray("queryString");
        foreach (var parameter in QueryParameter.Parse(redacted.Url))
        {
            writer.WriteStartObject();
            writer.WriteString("name", parameter.Name);
            writer.WriteString("value", parameter.Value);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        if (capture.RequestBody is not null)
        {
            writer.WriteStartObject("postData");
            writer.WriteString("mimeType", BodyFormatter.FindHeader(redacted.RequestHeaders, "Content-Type") ?? string.Empty);
            writer.WriteString("text", redacted.RequestBody.Text ?? string.Empty);
            var comment = BodyComment(redacted.RequestBody);
            if (comment is not null)
            {
                writer.WriteString("comment", comment);
            }

            writer.WriteEndObject();
        }

        writer.WriteNumber("headersSize", -1);
        writer.WriteNumber("bodySize", capture.RequestBody?.Length ?? 0);
        writer.WriteEndObject();
    }

    private static void WriteResponse(Utf8JsonWriter writer, CapturedExchange capture, RedactedCapture redacted)
    {
        var hasResponse = capture.StatusCode is not null;
        var body = redacted.ResponseBody;
        writer.WriteStartObject("response");
        writer.WriteNumber("status", capture.StatusCode ?? 0);
        writer.WriteString("statusText", capture.StatusCode is not null ? HttpReasonPhrase.For(capture.StatusCode.Value) : string.Empty);
        writer.WriteString("httpVersion", hasResponse ? HttpVersion : string.Empty);
        writer.WriteStartArray("cookies");
        foreach (var header in redacted.ResponseHeaders)
        {
            if (string.Equals(header.Name, "Set-Cookie", StringComparison.OrdinalIgnoreCase))
            {
                WriteSetCookie(writer, header.Value);
            }
        }

        writer.WriteEndArray();
        WriteHeaders(writer, redacted.ResponseHeaders);
        writer.WriteStartObject("content");
        writer.WriteNumber("size", body.Text is not null ? Encoding.UTF8.GetByteCount(body.Text) : capture.ResponseBody?.Length ?? 0);
        writer.WriteString("mimeType", BodyFormatter.FindHeader(redacted.ResponseHeaders, "Content-Type") ?? string.Empty);
        if (body.Text is not null)
        {
            writer.WriteString("text", body.Text);
        }

        var comment = BodyComment(body);
        if (comment is not null)
        {
            writer.WriteString("comment", comment);
        }

        writer.WriteEndObject();
        writer.WriteString("redirectURL", BodyFormatter.FindHeader(redacted.ResponseHeaders, "Location") ?? string.Empty);
        writer.WriteNumber("headersSize", -1);
        writer.WriteNumber("bodySize", capture.ResponseBody?.Length ?? (hasResponse ? 0 : -1));
        writer.WriteEndObject();
    }

    private static void WriteHeaders(Utf8JsonWriter writer, IReadOnlyList<CapturedHeader> headers)
    {
        writer.WriteStartArray("headers");
        foreach (var header in headers)
        {
            writer.WriteStartObject();
            writer.WriteString("name", header.Name);
            writer.WriteString("value", header.Value);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteCookie(Utf8JsonWriter writer, string cookie)
    {
        var equals = cookie.IndexOf('=', StringComparison.Ordinal);
        writer.WriteStartObject();
        writer.WriteString("name", equals < 0 ? cookie : cookie[..equals].Trim());
        writer.WriteString("value", equals < 0 ? string.Empty : cookie[(equals + 1)..].Trim());
        writer.WriteEndObject();
    }

    private static void WriteSetCookie(Utf8JsonWriter writer, string value)
    {
        var parts = value.Split(';', StringSplitOptions.TrimEntries);
        var equals = parts[0].IndexOf('=', StringComparison.Ordinal);
        writer.WriteStartObject();
        writer.WriteString("name", equals < 0 ? parts[0] : parts[0][..equals].Trim());
        writer.WriteString("value", equals < 0 ? string.Empty : parts[0][(equals + 1)..].Trim());
        foreach (var attribute in parts.Skip(1))
        {
            var separator = attribute.IndexOf('=', StringComparison.Ordinal);
            var name = separator < 0 ? attribute : attribute[..separator].Trim();
            var argument = separator < 0 ? string.Empty : attribute[(separator + 1)..].Trim();
            if (string.Equals(name, "Path", StringComparison.OrdinalIgnoreCase))
            {
                writer.WriteString("path", argument);
            }
            else if (string.Equals(name, "Domain", StringComparison.OrdinalIgnoreCase))
            {
                writer.WriteString("domain", argument);
            }
            else if (string.Equals(name, "HttpOnly", StringComparison.OrdinalIgnoreCase))
            {
                writer.WriteBoolean("httpOnly", true);
            }
            else if (string.Equals(name, "Secure", StringComparison.OrdinalIgnoreCase))
            {
                writer.WriteBoolean("secure", true);
            }
        }

        writer.WriteEndObject();
    }

    private static string? BodyComment(RedactedBody body)
    {
        var parts = new List<string>();
        if (body.Text is null && body.Note is not null)
        {
            parts.Add("Left out: " + body.Note);
        }
        else if (body.Note is not null)
        {
            parts.Add(body.Note);
        }

        if (body.IsTruncated)
        {
            parts.Add("Overture cut this body short.");
        }

        return parts.Count == 0 ? null : string.Join(' ', parts);
    }

    private static string? EntryComment(CapturedExchange capture, RedactedCapture redacted)
    {
        var parts = new List<string>();
        if (capture.State == CaptureState.InProgress)
        {
            parts.Add("The exchange was still in progress.");
        }

        if (redacted.Failure is not null)
        {
            parts.Add(redacted.Failure);
        }

        if (capture.Note is not null)
        {
            parts.Add(capture.Note);
        }

        if (capture.DetailsOmitted)
        {
            parts.Add("Headers were left out because they were too large to transfer.");
        }

        return parts.Count == 0 ? null : string.Join(' ', parts);
    }

    private static double Round(double milliseconds)
    {
        return milliseconds < 0 ? -1 : Math.Round(milliseconds, 3);
    }
}
