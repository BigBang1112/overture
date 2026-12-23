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
    private const string LoadingNote = "Loading…";

    /// <summary>
    /// How long reading bodies may take before the inspector says it is loading. Reads are usually far quicker, and
    /// saying so for those would only flash the message.
    /// </summary>
    public static readonly TimeSpan LoadingDelay = TimeSpan.FromMilliseconds(300);
    private readonly CapturedExchange _capture;
    private readonly ILogger _logger;
    private CancellationToken _cancellation;
    private bool _loaded;
    private ImagePreview? _requestImage;
    private ImagePreview? _responseImage;
    private bool _loadingShown;

    private InspectorViewModel(CapturedExchange capture, ILogger logger)
    {
        _capture = capture;
        _logger = logger;
        Title = $"{capture.Method} {capture.Url}";
        RequestHeaders = capture.RequestHeaders;
        ResponseHeaders = capture.ResponseHeaders;
        QueryParameters = capture.Kind == CaptureKind.Http ? QueryParameter.Parse(capture.Url) : [];
        RequestHex = new HexBodyPreview(capture.RequestBody);
        ResponseHex = new HexBodyPreview(capture.ResponseBody);
        RuleTraces = BuildRuleTraces(capture);
        ShowLargeBodiesCommand = new UiCommand(() => LoadBodiesAsync(force: true).Forget(_logger));
        Show(Placeholder(capture.RequestBody, capture.RequestHeaders), Placeholder(capture.ResponseBody, capture.ResponseHeaders));
        _loaded = !NeedsLoading(capture.RequestBody) && !NeedsLoading(capture.ResponseBody);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Title { get; }

    /// <summary>The id of the capture this shows a snapshot of.</summary>
    public long CaptureId => _capture.Id;

    /// <summary>Whether this is a tunnel, which has no HTTP bodies, bytes, or rules to show.</summary>
    public bool IsTunnel => _capture.Kind == CaptureKind.Tunnel;

    /// <summary>A HEAD response has no body, but the request itself can still carry one.</summary>
    public bool HasBodyTabs => !IsTunnel &&
        (_capture.Method != "HEAD" || _capture.RequestBody is { Length: > 0 } or { IsComplete: false });

    /// <summary>Whether the response has arrived, so it can be copied.</summary>
    public bool HasResponse => _capture.StatusCode is not null;

    /// <summary>Whether the request can be copied as a curl command; a tunnel has no HTTP request to repeat.</summary>
    public bool CanCopyAsCurl => _capture.Kind != CaptureKind.Tunnel;

    /// <summary>Whether Edit and resend applies: to HTTP requests, not tunnels or requests the proxy couldn't read.</summary>
    public bool CanResend => _capture.Kind == CaptureKind.Http && Uri.TryCreate(_capture.Url, UriKind.Absolute, out _);

    public IReadOnlyList<InspectorField> Fields { get; private set; } = [];

    /// <summary>What the request and response rules did, in that order, for the rules that ran.</summary>
    public IReadOnlyList<RuleTrace> RuleTraces { get; }

    public bool HasRuleTraces => RuleTraces.Count > 0;

    public IReadOnlyList<CapturedHeader> RequestHeaders { get; }

    public IReadOnlyList<CapturedHeader> ResponseHeaders { get; }

    public bool HasRequestHeaders => RequestHeaders.Count > 0;

    public bool HasResponseHeaders => ResponseHeaders.Count > 0;

    /// <summary>The URL's query parameters, decoded; the Query tab shows only when there are some.</summary>
    public IReadOnlyList<QueryParameter> QueryParameters { get; }

    public bool HasQueryParameters => QueryParameters.Count > 0;

    public string RequestRaw { get; private set; } = string.Empty;

    public string ResponseRaw { get; private set; } = string.Empty;

    public string? RequestNote { get; private set; }

    public string? ResponseNote { get; private set; }

    /// <summary>The request body on the Body tab.</summary>
    public BodyView RequestBody { get; private set; } = BodyView.Blank;

    /// <summary>The response body on the Body tab.</summary>
    public BodyView ResponseBody { get; private set; } = BodyView.Blank;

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
        var requestImage = ImagePreview.LoadAsync(_capture.RequestBody, _capture.RequestHeaders, cancellationToken);
        var responseImage = ImagePreview.LoadAsync(_capture.ResponseBody, _capture.ResponseHeaders, cancellationToken);
        var reading = Task.WhenAll(request, response, requestImage, responseImage);

        // A forced load keeps showing the deferred bodies until it is done.
        if (!force && await Task.WhenAny(reading, Task.Delay(LoadingDelay, cancellationToken)) != reading &&
            !cancellationToken.IsCancellationRequested)
        {
            _loadingShown = true;
            Show(Placeholder(_capture.RequestBody, _capture.RequestHeaders),
                Placeholder(_capture.ResponseBody, _capture.ResponseHeaders));
        }

        await reading;
        cancellationToken.ThrowIfCancellationRequested();
        _loaded = true;
        _requestImage = await requestImage;
        _responseImage = await responseImage;
        Show(await request, await response);
    }

    /// <summary>Fills the body views, and the overview fields that describe the bodies.</summary>
    private void Show(BodyPreview request, BodyPreview response)
    {
        var capture = _capture;
        var tunneled = capture.Kind == CaptureKind.Tunnel;
        var requestPending = IsQuietlyLoading(request);
        var responsePending = IsQuietlyLoading(response);
        if (requestPending)
        {
            request = request with { Note = null };
        }

        if (responsePending)
        {
            response = response with { Note = null };
        }

        RequestRaw = BuildRaw(RequestLine(capture), capture.RequestHeaders, request);
        ResponseRaw = capture.StatusCode is null
            ? NoResponse(capture)
            : BuildRaw(StatusLine(capture), capture.ResponseHeaders, response);
        RequestNote = request.Note;
        ResponseNote = tunneled ? capture.TunnelReason : response.Note;
        RequestBody = requestPending
            ? BodyView.Blank
            : BodyView.Choose(
                capture.RequestBody, request, _requestImage, loading: request.Note == LoadingNote,
                BodyFormatter.MediaTypeOf(capture.RequestHeaders));
        ResponseBody = capture.StatusCode is null
            ? BodyView.Message(NoResponse(capture))
            : responsePending
                ? BodyView.Blank
                : BodyView.Choose(
                    capture.ResponseBody, response, _responseImage, loading: response.Note == LoadingNote,
                    BodyFormatter.MediaTypeOf(capture.ResponseHeaders));
        HasDeferredBodies = request.IsDeferred || response.IsDeferred;
        Fields = BuildFields(capture, request, response);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    private static string NoResponse(CapturedExchange capture)
    {
        return capture.State == CaptureState.InProgress ? "No response yet." : "No response.";
    }

    /// <summary>Whether a body is still being read, but not yet for long enough to say so.</summary>
    private bool IsQuietlyLoading(BodyPreview preview)
    {
        return preview.Note == LoadingNote && !_loadingShown;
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

    private static List<InspectorField> BuildFields(CapturedExchange capture, BodyPreview request, BodyPreview response)
    {
        var fields = new List<InspectorField> { new("Status", DescribeStatus(capture)) };

        // Only Windows and Linux report which process connected, so elsewhere the field would always say Unknown.
        if (capture.ClientProcess is not null || OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
        {
            fields.Add(new InspectorField(
                "Process", capture.ClientProcess?.Name is { Length: > 0 } name ? name : "Unknown"));
        }

        if (capture.Failure is not null)
        {
            fields.Add(new InspectorField("Failure", capture.Failure));
        }

        if (capture.TunnelReason is not null)
        {
            fields.Add(new InspectorField("Why tunneled", capture.TunnelReason));
        }

        if (capture.Note is not null)
        {
            fields.Add(new InspectorField("Note", capture.Note));
        }

        var rules = new[]
        {
            capture.RequestRule is not null ? RuleTrace.Brief(capture.RequestRule, "OnRequest") : null,
            capture.ResponseRule is not null ? RuleTrace.Brief(capture.ResponseRule, "OnResponse") : null
        }.OfType<string>().ToArray();
        if (rules.Length > 0)
        {
            fields.Add(new InspectorField("Rules", string.Join("; ", rules)));
        }

        if (capture.DetailsOmitted)
        {
            fields.Add(new InspectorField(
                "Details", capture.RequestRule is null && capture.ResponseRule is null
                    ? "Headers, and any rule details, were left out because they were too large to transfer."
                    : "Headers were left out because they were too large to transfer."));
        }

        var timing = new List<InspectorField>
        {
            new("Started", FormatStarted(capture.StartedAt, DateTimeOffset.Now))
        };

        if (capture.Throttle is not null)
        {
            // Explains timings slower than the real network's.
            timing.Add(new InspectorField(
                "Slow network", $"{capture.Throttle.Limits.Describe()}, the limits for {capture.Throttle.Host ?? "all hosts"}"));
        }

        var timings = capture.Timings;
        if (timings.ConnectMilliseconds is not null)
        {
            timing.Add(new InspectorField("Connection", $"New connection, opened in {FormatDuration(timings.ConnectMilliseconds.Value)}"));
        }
        else if (timings.ConnectionReused)
        {
            timing.Add(new InspectorField("Connection", "Reused an existing connection"));
        }

        if (timings.TlsHandshakeMilliseconds is not null)
        {
            // Only the handshake with the server is timed; the client's happened when its tunnel opened.
            timing.Add(new InspectorField("TLS handshake with server", FormatDuration(timings.TlsHandshakeMilliseconds.Value)));
        }

        if (timings.TimeToFirstByteMilliseconds is not null)
        {
            timing.Add(new InspectorField("Time to first byte", FormatDuration(timings.TimeToFirstByteMilliseconds.Value)));
        }

        if (timings.DownloadMilliseconds is not null)
        {
            timing.Add(new InspectorField("Download", FormatDuration(timings.DownloadMilliseconds.Value)));
        }

        timing.Add(new InspectorField(
            capture.Kind == CaptureKind.Tunnel ? "Open for" : "Total",
            timings.TotalMilliseconds is not null ? FormatDuration(timings.TotalMilliseconds.Value) : "In progress"));

        var sizes = new List<InspectorField>();
        if (capture.Kind == CaptureKind.Tunnel)
        {
            // Counted on the client's side: in a decrypted tunnel, the server's side is a separate TLS session.
            if (capture.BytesSent is not null)
            {
                sizes.Add(new InspectorField("Sent by client", BodyFormatter.FormatSize(capture.BytesSent.Value)));
            }

            if (capture.BytesReceived is not null)
            {
                sizes.Add(new InspectorField("Received by client", BodyFormatter.FormatSize(capture.BytesReceived.Value)));
            }
        }
        else
        {
            AddBodyField(sizes, "Request body", capture.RequestBody, request);
            AddBodyField(sizes, "Response body", capture.ResponseBody, response);
        }

        return Grouped(fields, timing, TlsFields(capture), sizes);
    }

    /// <summary>Joins groups of fields, marking where each group after the first begins.</summary>
    private static List<InspectorField> Grouped(params List<InspectorField>[] groups)
    {
        var fields = new List<InspectorField>();
        foreach (var group in groups)
        {
            for (var index = 0; index < group.Count; index++)
            {
                fields.Add(index == 0 && fields.Count > 0 ? group[index] with { StartsGroup = true } : group[index]);
            }
        }

        return fields;
    }

    private static List<RuleTrace> BuildRuleTraces(CapturedExchange capture)
    {
        var traces = new List<RuleTrace>();
        if (capture.RequestRule is not null)
        {
            traces.Add(RuleTrace.Create(capture.RequestRule, "request", "OnRequest", capture.RequestBody));
        }

        if (capture.ResponseRule is not null)
        {
            traces.Add(RuleTrace.Create(capture.ResponseRule, "response", "OnResponse", capture.ResponseBody));
        }

        return traces;
    }

    private static List<InspectorField> TlsFields(CapturedExchange capture)
    {
        // Overture having TLS with the client is what decrypting means, so that needs no field of its own.
        var fields = new List<InspectorField>();
        if (capture.ClientTls is not null)
        {
            fields.Add(new InspectorField("TLS with client", DescribeTls(capture.ClientTls)));
        }

        if (capture.UpstreamTls is not null)
        {
            fields.Add(new InspectorField("TLS with server", DescribeTls(capture.UpstreamTls)));
        }

        if (capture.UpstreamTls?.CertificateProblem is not null)
        {
            fields.Add(new InspectorField(
                "Server certificate", "Invalid, but allowed in Settings. " + capture.UpstreamTls.CertificateProblem));
        }

        // No key exchange field: the platform doesn't report the negotiated group, and a field that always says so
        // tells nothing about this capture.
        return fields;
    }

    /// <summary>The start time, with the date for captures from an earlier day than <paramref name="now"/>.</summary>
    internal static string FormatStarted(DateTimeOffset startedAt, DateTimeOffset now)
    {
        var local = startedAt.ToLocalTime();
        var time = local.ToString("HH:mm:ss.fff", CultureInfo.CurrentCulture);
        return local.Date == now.ToLocalTime().Date
            ? time
            : $"{local.ToString("d", CultureInfo.CurrentCulture)} {time}";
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

        var size = BodyFormatter.FormatSize(body.Length) + (body.IsComplete || body.IsInterrupted ? string.Empty : " so far");
        fields.Add(new InspectorField(label, preview.Note is not null ? $"{size}. {preview.Note}" : size));
    }

    private static string DescribeStatus(CapturedExchange capture)
    {
        var state = capture.State switch
        {
            CaptureState.InProgress => capture.Kind == CaptureKind.Tunnel && capture.StatusCode == 200 ? "open" : "in progress",
            CaptureState.Failed => capture.FailureKind switch
            {
                FailureKind.ClientClosed => "client disconnected",
                FailureKind.ServerClosed => "server disconnected",
                FailureKind.TimedOut => "timed out",
                _ => "failed"
            },
            _ => capture.Kind == CaptureKind.Tunnel ? "closed" : null
        };

        if (capture.StatusCode is null)
        {
            state ??= "completed";
            return char.ToUpper(state[0], CultureInfo.CurrentCulture) + state[1..];
        }

        // A finished request needs no state after its status.
        var status = StatusLine(capture)["HTTP/1.1 ".Length..];
        return state is null ? status : $"{status} ({state})";
    }
}
