using System.Diagnostics;
using System.Text;
using Overture.Contracts.Agents;
using Overture.Contracts.Captures;
using Overture.Desktop.Capture;
using Overture.Desktop.Inspector;
using Overture.Desktop.Settings;
using Overture.Desktop.Sharing;

namespace Overture.Desktop.Agents;

/// <summary>
/// Answers the MCP helper's requests from the desktop's captures. It reads the sharing settings on every request,
/// so a change applies to the next call, and sends only redacted captures. Call it on the UI thread.
/// </summary>
internal sealed class AgentService(
    CaptureViewModel captures,
    SettingsStore settings,
    Func<Redactor> createRedactor,
    AgentActions actions,
    AgentActivityLog activity)
{
    private const string AccessOffMessage =
        "Overture doesn't let agents see captures. The user can choose which captures agents see in Overture, under Settings → Agents.";

    private const string ControlOffMessage =
        "Overture doesn't let agents control it. The user can allow it in Overture, under Settings → Agents.";

    /// <summary>How long a recording change may take to reach the proxy and come back.</summary>
    private static readonly TimeSpan RecordingTimeout = TimeSpan.FromSeconds(5);

    /// <summary>How often a wait for a capture looks again.</summary>
    private static readonly TimeSpan WaitInterval = TimeSpan.FromMilliseconds(100);

    public async Task<AgentReply> HandleAsync(AgentRequest request, CancellationToken cancellationToken)
    {
        var reply = request switch
        {
            GetStatusRequest => Status(),
            ListCapturesRequest list => List(list),
            GetCaptureRequest get => await GetAsync(get.Id, cancellationToken),
            WaitForCaptureRequest wait => await WaitAsync(wait, cancellationToken),
            SetRecordingRequest recording => await SetRecordingAsync(recording.IsRecording, cancellationToken),
            ShowCaptureRequest show => Show(show.Id),
            _ => new AgentError(AgentErrorCode.InvalidRequest, "Overture doesn't know this request.")
        };
        activity.Add(Describe(request, reply));
        return reply;
    }

    private static string Describe(AgentRequest request, AgentReply reply)
    {
        var action = request switch
        {
            GetStatusRequest => "Read the status",
            ListCapturesRequest => "Listed requests",
            GetCaptureRequest get => $"Read request {get.Id}",
            WaitForCaptureRequest => "Waited for a request",
            SetRecordingRequest { IsRecording: true } => "Resumed recording",
            SetRecordingRequest => "Paused recording",
            ShowCaptureRequest show => $"Selected request {show.Id}",
            _ => "Sent an unknown request"
        };
        return reply switch
        {
            CaptureList list => $"{action}: {list.Captures.Count} shown",
            CaptureDetails details when request is WaitForCaptureRequest => $"{action}: got request {details.Capture.Summary.Id}",
            AgentDone when request is WaitForCaptureRequest => $"{action}: none in time",
            AgentError error => $"{action}: refused, {error.Code switch
            {
                AgentErrorCode.AccessOff => "agents can't see requests",
                AgentErrorCode.ControlOff => "agent control is off",
                AgentErrorCode.NotShared => "not shared",
                AgentErrorCode.Cleared => "cleared",
                AgentErrorCode.NotFound => "no such request",
                AgentErrorCode.ProxyNotRunning => "the proxy isn't running",
                _ => "invalid request"
            }}",
            _ => action
        };
    }

    private async Task<AgentReply> SetRecordingAsync(bool isRecording, CancellationToken cancellationToken)
    {
        if (!settings.Current.AgentControl)
        {
            return new AgentError(AgentErrorCode.ControlOff, ControlOffMessage);
        }

        if (captures.IsRecording != isRecording)
        {
            if (!await actions.SetRecordingAsync(isRecording, cancellationToken))
            {
                return new AgentError(
                    AgentErrorCode.ProxyNotRunning, "Overture's proxy isn't running, so recording can't change now.");
            }

            // The proxy confirms the change, which then shows in the app.
            var waited = Stopwatch.StartNew();
            while (captures.IsRecording != isRecording && waited.Elapsed < RecordingTimeout)
            {
                await Task.Delay(20, cancellationToken);
            }
        }

        return captures.IsRecording == isRecording
            ? new AgentDone(isRecording
                ? "Recording is on."
                : "Recording is paused. Traffic still goes through the proxy but isn't captured.")
            : new AgentError(AgentErrorCode.ProxyNotRunning, "Overture's proxy didn't confirm the change in time.");
    }

    private AgentReply Show(long id)
    {
        if (!settings.Current.AgentControl)
        {
            return new AgentError(AgentErrorCode.ControlOff, ControlOffMessage);
        }

        if (Visible(id) is AgentError error)
        {
            return error;
        }

        actions.ShowCapture(id);
        return new AgentDone($"Request {id} is selected in Overture.");
    }

    /// <summary>Null when agents may see the capture, or the error that says why they may not.</summary>
    private AgentError? Visible(long id)
    {
        if (settings.Current.AgentAccess == AgentAccess.None)
        {
            return new AgentError(AgentErrorCode.AccessOff, AccessOffMessage);
        }

        return captures.Find(id, out var capture) switch
        {
            CaptureLookup.Cleared => new AgentError(
                AgentErrorCode.Cleared, $"Capture {id} was cleared from Overture, so its details are gone."),
            CaptureLookup.Unknown => new AgentError(
                AgentErrorCode.NotFound, $"Overture has no capture {id}. list_captures shows the captures agents can see."),
            _ when DetailOf(capture!) is null => new AgentError(
                AgentErrorCode.NotShared,
                $"Capture {id} isn't shared with agents. The user can share it from Overture's request list."),
            _ => null
        };
    }

    private AgentStatus Status()
    {
        var current = settings.Current;
        return new AgentStatus
        {
            ProxyAddress = captures.ProxyAddress,
            Listening = captures.ListeningText,
            IsRecording = captures.IsRecording,
            HttpsInspection = captures.Inspection.IsEnabled,
            Access = current.AgentAccess,
            DetailForAll = current.AgentAccess == AgentAccess.All ? current.AgentDetail : null,
            AgentControl = current.AgentControl
        };
    }

    private AgentReply List(ListCapturesRequest request)
    {
        if (settings.Current.AgentAccess == AgentAccess.None)
        {
            return new AgentError(AgentErrorCode.AccessOff, AccessOffMessage);
        }

        if (request.Limit is < 1 or > ListCapturesRequest.MaxLimit)
        {
            return new AgentError(
                AgentErrorCode.InvalidRequest, $"The limit must be from 1 to {ListCapturesRequest.MaxLimit}.");
        }

        if (request.StatusClass is < 1 or > 5)
        {
            return new AgentError(AgentErrorCode.InvalidRequest, "The status class must be from 1 to 5, as in 4 for 4xx.");
        }

        var redactor = createRedactor();
        var matches = captures.Captures
            .Reverse()
            .Where(capture => Matches(capture, request))
            .Select(capture => (Capture: capture, Detail: DetailOf(capture)))
            .Where(entry => entry.Detail is not null)
            .Take(request.Limit + 1)
            .Select(entry => Summarize(entry.Capture, entry.Detail!.Value, redactor))
            .ToList();
        long? nextBefore = null;
        if (matches.Count > request.Limit)
        {
            matches.RemoveAt(matches.Count - 1);
            nextBefore = matches[^1].Id;
        }

        return new CaptureList(matches, nextBefore);
    }

    private async Task<AgentReply> GetAsync(long id, CancellationToken cancellationToken)
    {
        if (Visible(id) is AgentError error)
        {
            return error;
        }

        captures.Find(id, out var capture);
        return await DescribeAsync(capture!, DetailOf(capture!)!.Value, createRedactor(), cancellationToken);
    }

    /// <summary>
    /// Returns the first capture newer than the request's starting point that matches, has finished, and agents may
    /// see; or says that none did in time. It looks again until then, checking access each time.
    /// </summary>
    private async Task<AgentReply> WaitAsync(WaitForCaptureRequest request, CancellationToken cancellationToken)
    {
        if (request.TimeoutSeconds is < 1 or > WaitForCaptureRequest.MaxTimeoutSeconds)
        {
            return new AgentError(
                AgentErrorCode.InvalidRequest,
                $"The timeout must be from 1 to {WaitForCaptureRequest.MaxTimeoutSeconds} seconds.");
        }

        if (request.StatusClass is < 1 or > 5)
        {
            return new AgentError(AgentErrorCode.InvalidRequest, "The status class must be from 1 to 5, as in 4 for 4xx.");
        }

        var filter = new ListCapturesRequest
        {
            Host = request.Host,
            StatusClass = request.StatusClass,
            Method = request.Method,
            NewerThan = request.After ?? captures.Captures.LastOrDefault()?.Id ?? 0
        };
        var timeout = TimeSpan.FromSeconds(request.TimeoutSeconds);
        var waited = Stopwatch.StartNew();
        while (true)
        {
            if (settings.Current.AgentAccess == AgentAccess.None)
            {
                return new AgentError(AgentErrorCode.AccessOff, AccessOffMessage);
            }

            var matches = captures.Captures
                .Where(capture => Matches(capture, filter) && DetailOf(capture) is not null)
                .ToList();
            if (matches.FirstOrDefault(capture => capture.State != CaptureState.InProgress) is { } finished)
            {
                return await DescribeAsync(finished, DetailOf(finished)!.Value, createRedactor(), cancellationToken);
            }

            if (waited.Elapsed >= timeout)
            {
                return new AgentDone(NothingArrived(request, matches));
            }

            await Task.Delay(WaitInterval, cancellationToken);
        }
    }

    /// <summary>Why a wait ended empty, with what might explain it.</summary>
    private string NothingArrived(WaitForCaptureRequest request, List<CapturedExchange> inProgress)
    {
        var seconds = request.TimeoutSeconds == 1 ? "1 second" : $"{request.TimeoutSeconds} seconds";
        var text = new StringBuilder($"No matching request finished within {seconds}.");
        if (inProgress.Count > 0)
        {
            text.Append($" Request {inProgress[0].Id} matches but is still in progress.");
        }

        if (!captures.IsRecording)
        {
            text.Append(" Recording is paused, so Overture isn't capturing new requests.");
        }

        if (settings.Current.AgentAccess == AgentAccess.Shared)
        {
            text.Append(" Agents see only requests the user shares, so a new request counts once the user shares it.");
        }

        return text.ToString();
    }

    /// <summary>The capture in as much detail as it is shared: the same redaction as the Copy menu's summary.</summary>
    public static async Task<CaptureDetails> DescribeAsync(
        CapturedExchange capture, AgentDetail detail, Redactor redactor, CancellationToken cancellationToken)
    {
        var shared = detail == AgentDetail.Summary
            ? capture with { RequestHeaders = [], ResponseHeaders = [] }
            : capture;
        var requestBody = DecodedBody.None;
        var responseBody = DecodedBody.None;
        if (detail == AgentDetail.HeadersAndBodies)
        {
            requestBody = await BodyFormatter.DecodeAsync(
                capture.RequestBody, capture.RequestHeaders, BodyFormatter.AutomaticTextLimit, cancellationToken);
            responseBody = await BodyFormatter.DecodeAsync(
                capture.ResponseBody, capture.ResponseHeaders, BodyFormatter.AutomaticTextLimit, cancellationToken);
        }

        var redacted = await Task.Run(() => redactor.Redact(shared, requestBody, responseBody), cancellationToken);
        var withHeaders = detail != AgentDetail.Summary;
        var withBodies = detail == AgentDetail.HeadersAndBodies;
        var details = new AgentCaptureDetail
        {
            Summary = Summarize(capture, detail, redactor),
            Timings = capture.Timings,
            Failure = redacted.Failure,
            TunnelReason = capture.TunnelReason,
            RequestHeaders = withHeaders ? redacted.RequestHeaders : null,
            ResponseHeaders = withHeaders ? redacted.ResponseHeaders : null,
            RequestBody = withBodies ? Body(capture.RequestBody, requestBody, redacted.RequestBody) : null,
            ResponseBody = withBodies ? Body(capture.ResponseBody, responseBody, redacted.ResponseBody) : null,
            Redacted = redacted.Report.Lines()
        };
        return new CaptureDetails(details, CaptureText.Summary(shared, redacted));
    }

    private static AgentBody? Body(CapturedBody? body, DecodedBody decoded, RedactedBody redacted)
    {
        return body is null
            ? null
            : new AgentBody(redacted.Text, decoded.MediaType, body.Length, redacted.IsTruncated, redacted.Note);
    }

    private static AgentCapture Summarize(CapturedExchange capture, AgentDetail detail, Redactor redactor)
    {
        return new AgentCapture
        {
            Id = capture.Id,
            Kind = capture.Kind,
            State = capture.State,
            StartedAt = capture.StartedAt,
            Method = capture.Method,
            Url = redactor.RedactUrl(capture.Url, Redactor.UrlPlace, new RedactionReport()),
            Host = HostOf(capture),
            StatusCode = capture.StatusCode,
            DurationMilliseconds = capture.Timings.TotalMilliseconds,
            Detail = detail
        };
    }

    private static bool Matches(CapturedExchange capture, ListCapturesRequest request)
    {
        return (request.NewerThan is not { } newer || capture.Id > newer) &&
            (request.Before is not { } before || capture.Id < before) &&
            (request.Method is not { Length: > 0 } method || string.Equals(capture.Method, method, StringComparison.OrdinalIgnoreCase)) &&
            (request.StatusClass is not { } statusClass || capture.StatusCode / 100 == statusClass) &&
            (request.Host is not { Length: > 0 } host || string.Equals(HostOf(capture), host.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The host a capture went to; a tunnel's URL is only its host and port.</summary>
    private static string HostOf(CapturedExchange capture)
    {
        var url = capture.Url.Contains("://", StringComparison.Ordinal) ? capture.Url : "https://" + capture.Url;
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : capture.Url;
    }

    /// <summary>The detail agents may see of a capture, or null when they may not see it.</summary>
    private AgentDetail? DetailOf(CapturedExchange capture)
    {
        var current = settings.Current;
        var shared = captures.SharedDetail(capture.Id);
        return current.AgentAccess switch
        {
            AgentAccess.All => shared is { } detail && detail > current.AgentDetail ? detail : current.AgentDetail,
            AgentAccess.Shared => shared,
            _ => null
        };
    }
}
