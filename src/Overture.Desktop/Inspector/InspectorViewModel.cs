using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Overture.Contracts.Captures;

namespace Overture.Desktop.Inspector;

/// <summary>The inspector's view of one capture snapshot.</summary>
internal sealed class InspectorViewModel
{
    private InspectorViewModel(CapturedExchange capture)
    {
        Title = $"{capture.Method} {capture.Url}";
        RequestHeaders = capture.RequestHeaders;
        ResponseHeaders = capture.ResponseHeaders;

        var request = BodyFormatter.Format(capture.RequestBody, capture.RequestHeaders);
        var response = BodyFormatter.Format(capture.ResponseBody, capture.ResponseHeaders);
        var tunneled = capture.Kind == CaptureKind.Tunnel;

        RequestRaw = BuildRaw(RequestLine(capture), capture.RequestHeaders, request);
        ResponseRaw = capture.StatusCode is null
            ? "No response yet."
            : BuildRaw(StatusLine(capture), capture.ResponseHeaders, response);
        RequestNote = request.Note;
        ResponseNote = tunneled ? capture.TunnelReason : response.Note;
        RequestJson = DescribeJson(request, "request");
        ResponseJson = tunneled ? "Tunneled traffic is encrypted, so there is no JSON to show." : DescribeJson(response, "response");
        HasRequestJson = request.Json is not null;
        HasResponseJson = !tunneled && response.Json is not null;
        RequestXml = request.Xml;
        ResponseXml = tunneled ? null : response.Xml;
        RequestXmlNotice = DescribeXml(request.Xml, capture.RequestBody, "request");
        ResponseXmlNotice = tunneled
            ? "Tunneled traffic is encrypted, so there is no XML to show."
            : DescribeXml(response.Xml, capture.ResponseBody, "response");
        var unavailable = tunneled ? "Tunneled traffic is encrypted and wasn't captured."
            : capture.DetailsOmitted ? "The body was omitted from this capture." : null;
        RequestHex = new HexBodyPreview(capture.RequestBody, unavailable);
        ResponseHex = new HexBodyPreview(capture.ResponseBody, unavailable);
        RuleTraces = BuildRuleTraces(capture);
        Fields = BuildFields(capture, request, response);
    }

    public string Title { get; }

    public IReadOnlyList<InspectorField> Fields { get; }

    /// <summary>What the request and response rules did, in that order, for the rules that ran.</summary>
    public IReadOnlyList<RuleTrace> RuleTraces { get; }

    public bool HasRuleTraces => RuleTraces.Count > 0;

    public IReadOnlyList<CapturedHeader> RequestHeaders { get; }

    public IReadOnlyList<CapturedHeader> ResponseHeaders { get; }

    public bool HasRequestHeaders => RequestHeaders.Count > 0;

    public bool HasResponseHeaders => ResponseHeaders.Count > 0;

    public string RequestRaw { get; }

    public string ResponseRaw { get; }

    public string? RequestNote { get; }

    public string? ResponseNote { get; }

    public string RequestJson { get; }

    public string ResponseJson { get; }

    public bool HasRequestJson { get; }

    public bool HasResponseJson { get; }

    public XmlBodyPreview? RequestXml { get; }

    public XmlBodyPreview? ResponseXml { get; }

    public bool HasRequestXml => RequestXml?.Formatted is not null;

    public bool HasResponseXml => ResponseXml?.Formatted is not null;

    public string RequestXmlNotice { get; }

    public string ResponseXmlNotice { get; }

    public HexBodyPreview RequestHex { get; }

    public HexBodyPreview ResponseHex { get; }

    public static InspectorViewModel Create(CapturedExchange capture)
    {
        return new InspectorViewModel(capture);
    }

    public static string FormatDuration(double milliseconds)
    {
        return milliseconds < 1000
            ? string.Create(CultureInfo.CurrentCulture, $"{milliseconds:0} ms")
            : string.Create(CultureInfo.CurrentCulture, $"{milliseconds / 1000:0.0#} s");
    }

    private static string RequestLine(CapturedExchange capture)
    {
        return $"{capture.Method} {capture.Url} HTTP/1.1";
    }

    private static string StatusLine(CapturedExchange capture)
    {
        var code = capture.StatusCode ?? 0;
        var reason = capture.Kind == CaptureKind.Tunnel && code == 200
            ? "Connection Established"
            : ReasonPhrases.GetReasonPhrase(code);
        return string.Create(CultureInfo.InvariantCulture, $"HTTP/1.1 {code} {reason}").TrimEnd();
    }

    private static string BuildRaw(string startLine, IReadOnlyList<CapturedHeader> headers, BodyPreview body)
    {
        var raw = new StringBuilder();
        raw.Append(startLine).Append('\n');
        foreach (var header in headers)
        {
            raw.Append(header.Name).Append(": ").Append(header.Value).Append('\n');
        }

        if (body.Text is { Length: > 0 } text)
        {
            raw.Append('\n').Append(text);
        }

        return raw.ToString();
    }

    private static string DescribeJson(BodyPreview body, string side)
    {
        if (body.Json is { } json)
        {
            return json;
        }

        if (body.LooksLikeJson)
        {
            return body.Note?.Contains("Showing the first", StringComparison.Ordinal) == true
                ? $"The {side} body preview is truncated, so it can't be formatted as JSON."
                : $"The {side} body is not valid JSON.";
        }

        return $"The {side} has no JSON body.";
    }

    private static string DescribeXml(XmlBodyPreview? xml, CapturedBody? body, string side)
    {
        if (xml is null)
        {
            return $"The {side} has no XML body.";
        }

        return body is { IsTruncated: true } or { IsComplete: false }
            ? $"The {side} preview doesn't contain a complete XML document. See Raw for the captured data."
            : $"The {side} XML couldn't be formatted. See Raw for the captured data.";
    }

    private static List<InspectorField> BuildFields(CapturedExchange capture, BodyPreview request, BodyPreview response)
    {
        var fields = new List<InspectorField>
        {
            new("Status", DescribeStatus(capture))
        };

        if (capture.Failure is { } failure)
        {
            fields.Add(new InspectorField("Failure", failure));
        }

        if (capture.TunnelReason is { } reason)
        {
            fields.Add(new InspectorField("Why tunneled", reason));
        }

        if (capture.Note is { } note)
        {
            fields.Add(new InspectorField("Note", note));
        }

        var rules = new[]
        {
            capture.RequestRule is { } requestRule ? RuleTrace.Brief(requestRule, "OnRequest") : null,
            capture.ResponseRule is { } responseRule ? RuleTrace.Brief(responseRule, "OnResponse") : null
        }.OfType<string>().ToArray();
        if (rules.Length > 0)
        {
            fields.Add(new InspectorField("Rules", string.Join("; ", rules)));
        }

        fields.Add(new InspectorField(
            "Started", capture.StartedAt.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.CurrentCulture)));

        var timings = capture.Timings;
        if (timings.ConnectMilliseconds is { } connect)
        {
            fields.Add(new InspectorField("Connection", $"New connection, opened in {FormatDuration(connect)}"));
        }
        else if (timings.ConnectionReused)
        {
            fields.Add(new InspectorField("Connection", "Reused an existing connection"));
        }

        AddTlsFields(fields, capture);

        if (timings.TimeToFirstByteMilliseconds is { } firstByte)
        {
            fields.Add(new InspectorField("Time to first byte", FormatDuration(firstByte)));
        }

        if (timings.DownloadMilliseconds is { } download)
        {
            fields.Add(new InspectorField("Download", FormatDuration(download)));
        }

        fields.Add(new InspectorField(
            capture.Kind == CaptureKind.Tunnel ? "Open for" : "Total",
            timings.TotalMilliseconds is { } total ? FormatDuration(total) : "In progress"));

        if (capture.Kind == CaptureKind.Tunnel)
        {
            if (capture.BytesSent is { } sent)
            {
                fields.Add(new InspectorField("Sent to server", BodyFormatter.FormatSize(sent)));
            }

            if (capture.BytesReceived is { } received)
            {
                fields.Add(new InspectorField("Received from server", BodyFormatter.FormatSize(received)));
            }
        }
        else
        {
            AddBodyField(fields, "Request body", capture.RequestBody, request);
            AddBodyField(fields, "Response body", capture.ResponseBody, response);
        }

        if (capture.DetailsOmitted)
        {
            fields.Add(new InspectorField(
                "Details", "Headers and bodies were left out because this capture was too large to transfer."));
        }

        return fields;
    }

    private static List<RuleTrace> BuildRuleTraces(CapturedExchange capture)
    {
        var traces = new List<RuleTrace>();
        if (capture.RequestRule is { } request)
        {
            traces.Add(RuleTrace.Create(request, "request", "OnRequest", capture.RequestBody));
        }

        if (capture.ResponseRule is { } response)
        {
            traces.Add(RuleTrace.Create(response, "response", "OnResponse", capture.ResponseBody));
        }

        return traces;
    }

    private static void AddTlsFields(List<InspectorField> fields, CapturedExchange capture)
    {
        if (capture.Kind == CaptureKind.Http && capture.IsInspected)
        {
            fields.Add(new InspectorField("HTTPS", "Decrypted by Overture"));
        }

        if (capture.ClientTls is { } client)
        {
            fields.Add(new InspectorField("Client TLS", DescribeTls(client)));
        }

        if (capture.UpstreamTls is { } upstream)
        {
            fields.Add(new InspectorField("Server TLS", DescribeTls(upstream)));
        }

        if (capture.Timings.TlsHandshakeMilliseconds is { } handshake)
        {
            fields.Add(new InspectorField("TLS handshake", FormatDuration(handshake)));
        }

        if (capture.ClientTls is not null || capture.UpstreamTls is not null)
        {
            fields.Add(new InspectorField(
                "Key exchange",
                "Not reported by the platform, so post-quantum key agreement can't be confirmed."));
        }
    }

    private static string DescribeTls(CapturedTls tls)
    {
        var protocol = tls.Protocol switch
        {
            "Tls13" => "TLS 1.3",
            "Tls12" => "TLS 1.2",
            "Tls11" => "TLS 1.1",
            "Tls" => "TLS 1.0",
            var other => other
        };

        return $"{protocol}, {tls.CipherSuite}";
    }

    private static void AddBodyField(List<InspectorField> fields, string label, CapturedBody? body, BodyPreview preview)
    {
        if (body is null)
        {
            return;
        }

        var size = BodyFormatter.FormatSize(body.Length) + (body.IsComplete ? string.Empty : " so far");
        fields.Add(new InspectorField(label, preview.Note is { } note ? $"{size}. {note}" : size));
    }

    private static string DescribeStatus(CapturedExchange capture)
    {
        var state = capture.State switch
        {
            CaptureState.InProgress => capture.Kind == CaptureKind.Tunnel && capture.StatusCode == 200 ? "open" : "in progress",
            CaptureState.Failed => "failed",
            _ => capture.Kind == CaptureKind.Tunnel ? "closed" : "completed"
        };

        return capture.StatusCode is not null
            ? $"{StatusLine(capture)["HTTP/1.1 ".Length..]} ({state})"
            : char.ToUpper(state[0], CultureInfo.CurrentCulture) + state[1..];
    }
}
