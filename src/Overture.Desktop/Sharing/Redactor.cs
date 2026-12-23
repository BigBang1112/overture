using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Overture.Contracts.Captures;
using Overture.Desktop.Inspector;

namespace Overture.Desktop.Sharing;

/// <summary>
/// Replaces secrets in captures before they are shared: values of credential headers and cookies, URL user info,
/// query, form, JSON, and XML fields with secret-like names, and values shaped like known tokens and keys. Names stay, so
/// the reader still sees what was sent. It covers known names and formats only, not every secret.
/// </summary>
internal sealed partial class Redactor(SecretNames names)
{
    /// <summary>What a secret value is replaced with.</summary>
    public const string Mask = "[redacted]";

    /// <summary>The longest body text shared, in characters.</summary>
    public const int SharedBodyLength = 16 * 1024;

    public const string UrlPlace = "URL";
    public const string RequestHeadersPlace = "Request headers";
    public const string ResponseHeadersPlace = "Response headers";
    public const string RequestBodyPlace = "Request body";
    public const string ResponseBodyPlace = "Response body";
    public const string FailurePlace = "Failure";

    /// <summary>Bodies up to this length are parsed whole, so JSON redaction follows the structure.</summary>
    private const int WholeBodyLength = 1024 * 1024;

    /// <summary>Extra text redacted past the shared length of a long body, so a value cut at the end is still found.</summary>
    private const int CutMargin = 4 * 1024;

    private static readonly JsonWriterOptions IndentedJson = new()
    {
        Indented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonWriterOptions CompactJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static Redactor BuiltIn { get; } = new(SecretNames.BuiltIn);

    /// <summary>Redacts a whole capture, with its bodies cut to <paramref name="bodyLength"/> characters.</summary>
    /// <param name="report">The report to add to, so several captures share one; null starts a new report.</param>
    public RedactedCapture Redact(
        CapturedExchange capture,
        DecodedBody requestBody,
        DecodedBody responseBody,
        int bodyLength = SharedBodyLength,
        RedactionReport? report = null)
    {
        report ??= new RedactionReport();
        var url = RedactUrl(capture.Url, UrlPlace, report);
        var requestHeaders = RedactHeaders(capture.RequestHeaders, RequestHeadersPlace, report);
        var request = RedactBody(requestBody, RequestBodyPlace, report, bodyLength);
        var responseHeaders = RedactHeaders(capture.ResponseHeaders, ResponseHeadersPlace, report);
        var response = RedactBody(responseBody, ResponseBodyPlace, report, bodyLength);
        var failure = capture.Failure is not null ? SecretValues.Redact(capture.Failure, FailurePlace, report) : null;
        return new RedactedCapture(url, requestHeaders, responseHeaders, request, response, failure, report);
    }

    public string RedactUrl(string url, string place, RedactionReport report)
    {
        var schemeEnd = url.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd >= 0)
        {
            var authorityStart = schemeEnd + 3;
            var authorityEnd = url.IndexOfAny(['/', '?', '#'], authorityStart);
            if (authorityEnd < 0)
            {
                authorityEnd = url.Length;
            }

            var at = url.LastIndexOf('@', authorityEnd - 1, authorityEnd - authorityStart);
            if (at >= 0)
            {
                url = string.Concat(url.AsSpan(0, authorityStart), Mask, url.AsSpan(at));
                report.Add(place, "user name and password");
            }
        }

        var queryStart = url.IndexOf('?', StringComparison.Ordinal);
        if (queryStart >= 0)
        {
            var queryEnd = url.IndexOf('#', queryStart);
            if (queryEnd < 0)
            {
                queryEnd = url.Length;
            }

            var query = RedactPairs(url[(queryStart + 1)..queryEnd], place, report);
            url = string.Concat(url.AsSpan(0, queryStart + 1), query, url.AsSpan(queryEnd));
        }

        return SecretValues.Redact(url, place, report);
    }

    public IReadOnlyList<CapturedHeader> RedactHeaders(IReadOnlyList<CapturedHeader> headers, string place, RedactionReport report)
    {
        var redacted = new CapturedHeader[headers.Count];
        for (var index = 0; index < headers.Count; index++)
        {
            var header = headers[index];
            redacted[index] = header with { Value = RedactHeader(header.Name, header.Value, place, report) };
        }

        return redacted;
    }

    /// <summary>Redacts body text by its media type, then cuts it to <paramref name="length"/> characters.</summary>
    public RedactedBody RedactBody(DecodedBody body, string place, RedactionReport report, int length = SharedBodyLength)
    {
        if (body.Text is null)
        {
            return new RedactedBody(null, IsTruncated: false, body.Note);
        }

        var source = body.Text.Length <= Math.Max(length, WholeBodyLength) ? body.Text : Cut(body.Text, length + CutMargin);
        var redacted = RedactText(source, body.MediaType, place, report);
        return redacted.Length <= length && source.Length == body.Text.Length
            ? new RedactedBody(redacted, IsTruncated: false, body.Note)
            : new RedactedBody(Cut(redacted, length), IsTruncated: true, body.Note);
    }

    /// <summary>Redacts text by its media type: JSON, XML, and form fields by name, and everything by value shape.</summary>
    public string RedactText(string text, string? mediaType, string place, RedactionReport report)
    {
        // Some clients send XML labeled as a form, so this comes first.
        if (XmlRedactor.IsXml(text, mediaType))
        {
            return SecretValues.Redact(XmlRedactor.Redact(text, names, place, report), place, report);
        }

        if (mediaType == "application/x-www-form-urlencoded")
        {
            return SecretValues.Redact(RedactPairs(text, place, report), place, report);
        }

        if (mediaType?.Contains("json", StringComparison.Ordinal) == true || text.TrimStart() is ['{' or '[', ..])
        {
            return TryRedactJson(text, IndentedJson, place, report) ??
                SecretValues.Redact(RedactJsonFields(text, place, report), place, report);
        }

        return SecretValues.Redact(text, place, report);
    }

    private static string Cut(string text, int length)
    {
        if (text.Length <= length)
        {
            return text;
        }

        // Never split a surrogate pair.
        return char.IsHighSurrogate(text[length - 1]) ? text[..(length - 1)] : text[..length];
    }

    private static string Unescape(string text)
    {
        return Uri.UnescapeDataString(text.Replace('+', ' '));
    }

    private string RedactHeader(string name, string value, string place, RedactionReport report)
    {
        if (value.Length == 0)
        {
            return value;
        }

        if (string.Equals(name, "Cookie", StringComparison.OrdinalIgnoreCase))
        {
            return RedactCookies(name, value, place, report);
        }

        if (string.Equals(name, "Set-Cookie", StringComparison.OrdinalIgnoreCase))
        {
            // Only the cookie's value is secret; its attributes, such as Path and Expires, stay.
            var end = value.IndexOf(';', StringComparison.Ordinal);
            var cookie = end < 0 ? value : value[..end];
            return RedactCookies(name, cookie, place, report) + (end < 0 ? string.Empty : value[end..]);
        }

        if (IsUrlHeader(name))
        {
            // A redirect or referring URL can carry the same query secrets as the request URL, such as an OAuth code.
            return RedactUrl(value, place, report);
        }

        if (!names.IsSecret(name, NameContext.Header))
        {
            return SecretValues.Redact(value, place, report);
        }

        report.Add(place, name);
        var space = value.IndexOf(' ', StringComparison.Ordinal);
        return name.EndsWith("Authorization", StringComparison.OrdinalIgnoreCase) && space > 0
            ? value[..(space + 1)] + Mask
            : Mask;
    }

    private static bool IsUrlHeader(string name)
    {
        return string.Equals(name, "Location", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "Content-Location", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "Referer", StringComparison.OrdinalIgnoreCase);
    }

    private static string RedactCookies(string name, string value, string place, RedactionReport report)
    {
        var cookies = value.Split(';');
        for (var index = 0; index < cookies.Length; index++)
        {
            var cookie = cookies[index];
            if (cookie.Trim().Length == 0)
            {
                continue;
            }

            var equals = cookie.IndexOf('=', StringComparison.Ordinal);
            cookies[index] = equals < 0 ? Mask : cookie[..(equals + 1)] + Mask;
            report.Add(place, name);
        }

        return string.Join(';', cookies);
    }

    /// <summary>Redacts <c>name=value</c> pairs joined by <c>&amp;</c>, as in a query string or form body.</summary>
    private string RedactPairs(string text, string place, RedactionReport report)
    {
        var pairs = text.Split('&');
        for (var index = 0; index < pairs.Length; index++)
        {
            var pair = pairs[index];
            var equals = pair.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0 || equals == pair.Length - 1)
            {
                continue;
            }

            var name = Unescape(pair[..equals]);
            if (names.IsSecret(name, NameContext.Query))
            {
                pairs[index] = pair[..(equals + 1)] + Mask;
                report.Add(place, name);
            }
        }

        return string.Join('&', pairs);
    }

    /// <summary>Redacts JSON that parses, writing it indented. Returns null for text that isn't valid JSON.</summary>
    private string? TryRedactJson(string text, JsonWriterOptions options, string place, RedactionReport report)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            var output = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(output, options))
            {
                WriteJson(writer, document.RootElement, secretName: null, place, report);
            }

            return Encoding.UTF8.GetString(output.WrittenSpan);
        }
    }

    /// <param name="secretName">The secret-like property this value is inside, whose strings are all redacted.</param>
    private void WriteJson(Utf8JsonWriter writer, JsonElement element, string? secretName, string place, RedactionReport report)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject())
                {
                    writer.WritePropertyName(property.Name);
                    var name = secretName ?? (names.IsSecret(property.Name, NameContext.Json) ? property.Name : null);
                    WriteJson(writer, property.Value, name, place, report);
                }

                writer.WriteEndObject();
                break;

            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteJson(writer, item, secretName, place, report);
                }

                writer.WriteEndArray();
                break;

            // Numbers and booleans stay, so fields such as max_tokens keep their values.
            case JsonValueKind.String when secretName is not null:
                var value = element.GetString()!;
                writer.WriteStringValue(value.Length == 0 ? value : Mask);
                if (value.Length > 0)
                {
                    report.Add(place, secretName);
                }

                break;

            case JsonValueKind.String:
                writer.WriteStringValue(RedactString(element.GetString()!, place, report));
                break;

            default:
                element.WriteTo(writer);
                break;
        }
    }

    /// <summary>Redacts a JSON string value, including JSON written inside it, such as a logged request body.</summary>
    private string RedactString(string value, string place, RedactionReport report)
    {
        var json = value.TrimStart() is ['{' or '[', ..] ? TryRedactJson(value, CompactJson, place, report) : null;
        if (json is not null)
        {
            return json;
        }

        return SecretValues.Redact(value, place, report);
    }

    /// <summary>
    /// Redacts string fields with secret-like names in JSON that doesn't parse, such as a body cut short. A value cut
    /// off at the end of the text is redacted too.
    /// </summary>
    private string RedactJsonFields(string text, string place, RedactionReport report)
    {
        return JsonStringField().Replace(text, match =>
        {
            var value = match.Groups["value"];
            var name = match.Groups["name"].Value;
            if (value.Length == 0 || !names.IsSecret(name, NameContext.Json))
            {
                return match.Value;
            }

            report.Add(place, name);
            var start = value.Index - match.Index;
            return string.Concat(match.Value.AsSpan(0, start), Mask, match.Value.AsSpan(start + value.Length));
        });
    }

    [GeneratedRegex("""
        "(?<name>(?:[^"\\\r\n]|\\.)*)"\s*:\s*"(?<value>(?:[^"\\]|\\.)*)(?:"|\\?\z)
        """)]
    private static partial Regex JsonStringField();
}
