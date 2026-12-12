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
internal sealed class AgentService(CaptureViewModel captures, SettingsStore settings, Func<Redactor> createRedactor)
{
    private const string AccessOffMessage =
        "Overture doesn't let agents see captures. The user can choose which captures agents see in Overture, under Settings → Agents.";

    public async Task<AgentReply> HandleAsync(AgentRequest request, CancellationToken cancellationToken)
    {
        return request switch
        {
            GetStatusRequest => Status(),
            ListCapturesRequest list => List(list),
            GetCaptureRequest get => await GetAsync(get.Id, cancellationToken),
            _ => new AgentError(AgentErrorCode.InvalidRequest, "Overture doesn't know this request.")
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
            DetailForAll = current.AgentDetail,
            AgentControl = false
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
        if (settings.Current.AgentAccess == AgentAccess.None)
        {
            return new AgentError(AgentErrorCode.AccessOff, AccessOffMessage);
        }

        switch (captures.Find(id, out var capture))
        {
            case CaptureLookup.Cleared:
                return new AgentError(
                    AgentErrorCode.Cleared, $"Capture {id} was cleared from Overture, so its details are gone.");
            case CaptureLookup.Unknown:
                return new AgentError(
                    AgentErrorCode.NotFound, $"Overture has no capture {id}. list_captures shows the captures agents can see.");
        }

        if (DetailOf(capture!) is not { } detail)
        {
            return new AgentError(
                AgentErrorCode.NotShared,
                $"Capture {id} isn't shared with agents. The user can share it from Overture's request list.");
        }

        return await DescribeAsync(capture!, detail, createRedactor(), cancellationToken);
    }

    /// <summary>The capture in as much detail as it is shared: the same redaction as the Copy menu's summary.</summary>
    private static async Task<CaptureDetails> DescribeAsync(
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
