using System.ComponentModel;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Overture.Contracts.Captures;

namespace Overture.Desktop.Inspector;

/// <summary>
/// The inspector's view of one capture snapshot. Everything but the bodies shows at once; the bodies load from disk
/// in the background and fill in the text views when they are ready.
/// </summary>
internal sealed class InspectorViewModel : INotifyPropertyChanged
{
    private const string LoadingNote = "Loading the body…";
    private readonly CapturedExchange _capture;
    private readonly ILogger _logger;
    private CancellationToken _cancellation;
    private bool _loaded;

    private InspectorViewModel(CapturedExchange capture, ILogger logger)
    {
        _capture = capture;
        _logger = logger;
        Title = $"{capture.Method} {capture.Url}";
        RequestHeaders = capture.RequestHeaders;
        ResponseHeaders = capture.ResponseHeaders;
        var tunneled = capture.Kind == CaptureKind.Tunnel;
        var unavailable = tunneled ? "Tunneled traffic is encrypted and wasn't captured." : null;
        RequestHex = new HexBodyPreview(capture.RequestBody, unavailable);
        ResponseHex = new HexBodyPreview(capture.ResponseBody, unavailable);
        RuleTraces = BuildRuleTraces(capture);
        ShowLargeBodiesCommand = new UiCommand(() => LoadBodiesAsync(force: true).Forget(_logger));
        Show(Placeholder(capture.RequestBody, capture.RequestHeaders), Placeholder(capture.ResponseBody, capture.ResponseHeaders));
        _loaded = !NeedsLoading(capture.RequestBody) && !NeedsLoading(capture.ResponseBody);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Title { get; }

    /// <summary>Whether the response has arrived, so it can be copied.</summary>
    public bool HasResponse => _capture.StatusCode is not null;

    /// <summary>Whether the request can be copied as a curl command; a tunnel has no HTTP request to repeat.</summary>
    public bool CanCopyAsCurl => _capture.Kind != CaptureKind.Tunnel;

    public IReadOnlyList<InspectorField> Fields { get; private set; } = [];

    /// <summary>What the request and response rules did, in that order, for the rules that ran.</summary>
    public IReadOnlyList<RuleTrace> RuleTraces { get; }

    public bool HasRuleTraces => RuleTraces.Count > 0;

    public IReadOnlyList<CapturedHeader> RequestHeaders { get; }

    public IReadOnlyList<CapturedHeader> ResponseHeaders { get; }

    public bool HasRequestHeaders => RequestHeaders.Count > 0;

    public bool HasResponseHeaders => ResponseHeaders.Count > 0;

    public string RequestRaw { get; private set; } = string.Empty;

    public string ResponseRaw { get; private set; } = string.Empty;

    public string? RequestNote { get; private set; }

    public string? ResponseNote { get; private set; }

    public string RequestJson { get; private set; } = string.Empty;

    public string ResponseJson { get; private set; } = string.Empty;

    public bool HasRequestJson { get; private set; }

    public bool HasResponseJson { get; private set; }

    public XmlBodyPreview? RequestXml { get; private set; }

    public XmlBodyPreview? ResponseXml { get; private set; }

    public bool HasRequestXml => RequestXml?.Formatted is not null;

    public bool HasResponseXml => ResponseXml?.Formatted is not null;

    public string RequestXmlNotice { get; private set; } = string.Empty;

    public string ResponseXmlNotice { get; private set; } = string.Empty;

    public HexBodyPreview RequestHex { get; }

    public HexBodyPreview ResponseHex { get; }

    /// <summary>Whether a body is too large to show as text until the user asks.</summary>
    public bool HasDeferredBodies { get; private set; }

    public UiCommand ShowLargeBodiesCommand { get; }

    /// <summary>The body loading in progress, for tests; complete when there is nothing to load.</summary>
    public Task Loading { get; private set; } = Task.CompletedTask;

    public static InspectorViewModel Create(CapturedExchange capture, ILogger? logger = null)
    {
        return new InspectorViewModel(capture, logger ?? NullLogger.Instance);
    }

    /// <summary>Loads the bodies from disk; cancel when another capture replaces this one.</summary>
    public Task StartLoading(CancellationToken cancellationToken)
    {
        _cancellation = cancellationToken;
        return _loaded ? Task.CompletedTask : LoadBodiesAsync(force: false);
    }

    public static string FormatDuration(double milliseconds)
    {
        return milliseconds < 1000
            ? string.Create(CultureInfo.CurrentCulture, $"{milliseconds:0} ms")
            : string.Create(CultureInfo.CurrentCulture, $"{milliseconds / 1000:0.0#} s");
    }

    private static bool NeedsLoading(CapturedBody? body)
    {
        return body is { Length: > 0 };
    }

    private static BodyPreview Placeholder(CapturedBody? body, IReadOnlyList<CapturedHeader> headers)
    {
        return NeedsLoading(body)
            ? new BodyPreview(null, null, LoadingNote, LooksLikeJson: false)
            : BodyFormatter.Format(body, [], headers);
    }

    private static async Task<BodyPreview> LoadSideAsync(
        CapturedBody? body, IReadOnlyList<CapturedHeader> headers, bool force, CancellationToken cancellationToken)
    {
        try
        {
            return await BodyFormatter.LoadAsync(body, headers, force, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new BodyPreview(null, null, "Overture couldn't read this body from disk.", LooksLikeJson: false);
        }
    }

    private Task LoadBodiesAsync(bool force)
    {
        Loading = LoadAsync(force, _cancellation);
        return Loading;
    }

    private async Task LoadAsync(bool force, CancellationToken cancellationToken)
    {
        var request = LoadSideAsync(_capture.RequestBody, _capture.RequestHeaders, force, cancellationToken);
        var response = LoadSideAsync(_capture.ResponseBody, _capture.ResponseHeaders, force, cancellationToken);
        await Task.WhenAll(request, response);
        cancellationToken.ThrowIfCancellationRequested();
        _loaded = true;
        Show(await request, await response);
    }

    /// <summary>Fills the body views, and the overview fields that describe the bodies.</summary>
    private void Show(BodyPreview request, BodyPreview response)
    {
        var capture = _capture;
        var tunneled = capture.Kind == CaptureKind.Tunnel;
        RequestRaw = BuildRaw(RequestLine(capture), capture.RequestHeaders, request);
        ResponseRaw = capture.StatusCode is null
            ? "No response yet."
            : BuildRaw(StatusLine(capture), capture.ResponseHeaders, response);
        RequestNote = request.Note;
        ResponseNote = tunneled ? capture.TunnelReason : response.Note;
        RequestJson = DescribeJson(request, capture.RequestBody, "request");
        ResponseJson = tunneled
            ? "Tunneled traffic is encrypted, so there is no JSON to show."
            : DescribeJson(response, capture.ResponseBody, "response");
        HasRequestJson = request.Json is not null;
        HasResponseJson = !tunneled && response.Json is not null;
        RequestXml = request.Xml;
        ResponseXml = tunneled ? null : response.Xml;
        RequestXmlNotice = DescribeXml(request, capture.RequestBody, "request");
        ResponseXmlNotice = tunneled
            ? "Tunneled traffic is encrypted, so there is no XML to show."
            : DescribeXml(response, capture.ResponseBody, "response");
        HasDeferredBodies = request.IsDeferred || response.IsDeferred;
        Fields = BuildFields(capture, request, response);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    internal static string RequestLine(CapturedExchange capture)
    {
        return $"{capture.Method} {capture.Url} HTTP/1.1";
    }

    internal static string StatusLine(CapturedExchange capture)
    {
        var code = capture.StatusCode ?? 0;
        var reason = capture.Kind == CaptureKind.Tunnel && code == 200
            ? "Connection Established"
            : HttpReasonPhrase.For(code);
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

    private static string DescribeJson(BodyPreview preview, CapturedBody? body, string side)
    {
        if (preview.Json is { } json)
        {
            return json;
        }

        if (preview.Note == LoadingNote)
        {
            return $"Loading the {side} body…";
        }

        if (preview.IsDeferred)
        {
            return $"The {side} body is large. Select Show large bodies as text on the Raw tab to format it.";
        }

        if (preview.LooksLikeJson)
        {
            return body is { IsComplete: false } or { StorageFailed: true }
                ? $"The {side} body isn't complete, so it can't be formatted as JSON yet."
                : $"The {side} body is not valid JSON.";
        }

        return $"The {side} has no JSON body.";
    }

    private static string DescribeXml(BodyPreview preview, CapturedBody? body, string side)
    {
        if (preview.Note == LoadingNote)
        {
            return $"Loading the {side} body…";
        }

        if (preview.IsDeferred)
        {
            return $"The {side} body is large. Select Show large bodies as text on the Raw tab to format it.";
        }

        if (preview.Xml is null)
        {
            return $"The {side} has no XML body.";
        }

        return body is { IsComplete: false } or { StorageFailed: true }
            ? $"The {side} body isn't a complete XML document yet. See Raw for what has arrived."
            : $"The {side} XML couldn't be formatted. See Raw for the captured data.";
    }

    private static List<InspectorField> BuildFields(CapturedExchange capture, BodyPreview request, BodyPreview response)
    {
        var fields = new List<InspectorField>
        {
            new("Status", DescribeStatus(capture)),
            new("Process", capture.ClientProcess?.Name is { Length: > 0 } name ? name : "Unknown")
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
                "Details", "Headers were left out because they were too large to transfer."));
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
