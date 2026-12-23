using System.ComponentModel;
using System.Text;
using Overture.Contracts.Agents;
using Overture.Contracts.Captures;
using Overture.Contracts.Rules;
using Overture.Desktop.Capture;
using Overture.Desktop.Inspection;
using Overture.Desktop.Inspector;
using Overture.Desktop.Proxy;
using Overture.Desktop.Rules;
using Overture.Desktop.Settings;
using Overture.Desktop.Sharing;
using Overture.Desktop.Throttling;

namespace Overture.Desktop.Agents;

/// <summary>
/// Answers the MCP helper's requests from the desktop's captures. It reads the sharing settings on every request,
/// so a change applies to the next call, and sends only redacted captures. Call it on the UI thread.
/// </summary>
internal sealed class AgentService(
    CaptureStore captures,
    ProxyStatusViewModel proxy,
    InspectionViewModel inspection,
    ThrottlingViewModel throttling,
    RulesViewModel rules,
    SettingsStore settings,
    Func<Redactor> createRedactor,
    AgentActions actions,
    AgentActivityLog activity)
{
    private const string AccessOffMessage =
        "Overture doesn't let agents see captures. The user can choose which captures agents see in Overture, under Settings → Agents.";

    private const string ControlOffMessage =
        "Overture doesn't let agents control it. The user can allow it in Overture, under Settings → Agents.";

    private const string RulesOffMessage =
        "Overture doesn't let agents work with rules. The user can allow it in Overture, under Settings → Agents.";

    /// <summary>The most compiler messages a rejected proposal lists.</summary>
    private const int MaxListedProblems = 20;

    /// <summary>How long a recording change may take to reach the proxy and come back.</summary>
    private static readonly TimeSpan RecordingTimeout = TimeSpan.FromSeconds(5);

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
            GetRulesRequest => GetRules(),
            ProposeRulesRequest propose => await ProposeRulesAsync(propose, cancellationToken),
            SetSlowNetworkRequest slow => SetSlowNetwork(slow),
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
            GetRulesRequest => "Read the rules",
            ProposeRulesRequest => "Proposed a rules change",
            SetSlowNetworkRequest { On: true } => "Turned the slow network on",
            SetSlowNetworkRequest => "Turned the slow network off",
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
                AgentErrorCode.RulesOff => "rules access is off",
                AgentErrorCode.InvalidScript => "the script doesn't compile",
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

        if (proxy.IsRecording != isRecording)
        {
            // The proxy confirms the change, which then shows in the app.
            var confirmed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnProxyChanged(object? sender, PropertyChangedEventArgs e)
            {
                if (proxy.IsRecording == isRecording)
                {
                    confirmed.TrySetResult();
                }
            }

            proxy.PropertyChanged += OnProxyChanged;
            try
            {
                if (!await actions.SetRecordingAsync(isRecording, cancellationToken))
                {
                    return new AgentError(
                        AgentErrorCode.ProxyNotRunning, "Overture's proxy isn't running, so recording can't change now.");
                }

                await confirmed.Task.WaitAsync(RecordingTimeout, cancellationToken);
            }
            catch (TimeoutException)
            {
                // Answered below from the state the app shows.
            }
            finally
            {
                proxy.PropertyChanged -= OnProxyChanged;
            }
        }

        return proxy.IsRecording == isRecording
            ? new AgentDone(isRecording
                ? "Recording is on."
                : "Recording is paused. Traffic still goes through the proxy but isn't captured.")
            : new AgentError(AgentErrorCode.ProxyNotRunning, "Overture's proxy didn't confirm the change in time.");
    }

    private AgentReply SetSlowNetwork(SetSlowNetworkRequest request)
    {
        if (!settings.Current.AgentControl)
        {
            return new AgentError(AgentErrorCode.ControlOff, ControlOffMessage);
        }

        if (request.Hosts?.Count > SetSlowNetworkRequest.MaxHosts)
        {
            return new AgentError(
                AgentErrorCode.InvalidRequest, $"Give at most {SetSlowNetworkRequest.MaxHosts} hosts.");
        }

        var problem = throttling.Configure(request.On, request.AllHosts, request.Hosts);
        if (problem is not null)
        {
            return new AgentError(AgentErrorCode.InvalidRequest, problem);
        }

        return new AgentDone(DescribeSlowNetwork(throttling.Snapshot()) +
            " Changes apply from the next request. Requests already under way keep their limits.");
    }

    /// <summary>The slow network in a sentence or a few lines, for agents.</summary>
    internal static string DescribeSlowNetwork(AgentSlowNetwork slow)
    {
        var text = new StringBuilder(slow.On
            ? "The slow network is on."
            : "The slow network is off, so traffic goes through at full speed. Saved limits:");
        text.Append(" All hosts: ").Append(slow.AllHosts.IsNone ? "full speed" : slow.AllHosts.Describe()).Append('.');
        foreach (var rule in slow.Hosts)
        {
            text.Append(' ').Append(rule.Host).Append(": ")
                .Append(rule.Limits.IsNone ? "full speed" : rule.Limits.Describe()).Append('.');
        }

        return text.ToString();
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
            ProxyAddress = proxy.ProxyAddress,
            Listening = proxy.ListeningText,
            IsRecording = proxy.IsRecording,
            HttpsInspection = inspection.IsEnabled,
            Access = current.AgentAccess,
            DetailForAll = current.AgentAccess == AgentAccess.All ? current.AgentDetail : null,
            AgentControl = current.AgentControl,
            AgentRules = current.AgentRules,
            SlowNetwork = throttling.Snapshot()
        };
    }

    private AgentReply GetRules()
    {
        if (!settings.Current.AgentRules)
        {
            return new AgentError(AgentErrorCode.RulesOff, RulesOffMessage);
        }

        return new AgentRules
        {
            Script = rules.SavedText,
            RunRules = rules.IsEnabled,
            Status = rules.StatusText,
            Problems = rules.IsEnabled ? rules.ProxyDiagnostics : [],
            HasUnsavedEdits = rules.IsDirty,
            LastProposal = rules.LastProposalState,
            ApiReference = RulesApiReference.Text
        };
    }

    /// <summary>
    /// Checks that a proposed script compiles and offers it to the user in the Rules tab. Nothing runs until the user
    /// applies it.
    /// </summary>
    private async Task<AgentReply> ProposeRulesAsync(ProposeRulesRequest request, CancellationToken cancellationToken)
    {
        if (!settings.Current.AgentRules)
        {
            return new AgentError(AgentErrorCode.RulesOff, RulesOffMessage);
        }

        var summary = request.Summary.Trim();
        if (request.Script.Length > ProposeRulesRequest.MaxScriptLength)
        {
            return new AgentError(AgentErrorCode.InvalidRequest,
                $"The script is longer than {ProposeRulesRequest.MaxScriptLength / 1024} KB.");
        }

        if (summary.Length is 0 or > ProposeRulesRequest.MaxSummaryLength)
        {
            return new AgentError(AgentErrorCode.InvalidRequest,
                $"Describe the change for the user in 1 to {ProposeRulesRequest.MaxSummaryLength} characters.");
        }

        if (string.Equals(request.Script, rules.SavedText, StringComparison.Ordinal))
        {
            return new AgentError(AgentErrorCode.InvalidRequest, "The script is the same as the saved one.");
        }

        var script = request.Script;
        var problems = await Task.Run(() => ScriptAnalyzer.Diagnose(script, cancellationToken), cancellationToken);
        var errors = problems.Where(problem => problem.IsError).ToList();
        if (errors.Count > 0)
        {
            return new AgentError(AgentErrorCode.InvalidScript,
                "The script doesn't compile, so it wasn't offered to the user:\n" + Describe(errors));
        }

        rules.Propose(new RulesProposal(script, summary));
        actions.ProposalReceived?.Invoke();
        var warnings = problems.Count == 0 ? string.Empty : "\nCompiler warnings:\n" + Describe(problems);
        return new AgentDone(
            "The script compiles, and Overture shows it to the user in the Rules tab with a diff. It runs only once " +
            "the user applies it, and Run rules is on. Call get_rules later to see whether the user applied it." + warnings);
    }

    private static string Describe(IReadOnlyList<ScriptProblem> problems)
    {
        var lines = problems.Take(MaxListedProblems).Select(problem => $"{problem.Location}: {problem.Id} {problem.Message}");
        var more = problems.Count > MaxListedProblems ? $"\n…and {problems.Count - MaxListedProblems} more." : string.Empty;
        return string.Join('\n', lines) + more;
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
    /// see; or says that none did in time. After one look at the captures already there, it checks each capture as it
    /// arrives, changes, or is shared, and looks at all of them again only when the settings change.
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
        // Completes with the capture to return, or with null when agents may no longer see captures.
        var found = new TaskCompletionSource<CapturedExchange?>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check(CapturedExchange capture)
        {
            if (capture.State != CaptureState.InProgress && Matches(capture, filter) && DetailOf(capture) is not null)
            {
                found.TrySetResult(capture);
            }
        }

        void CheckAll()
        {
            if (settings.Current.AgentAccess == AgentAccess.None)
            {
                found.TrySetResult(null);
                return;
            }

            foreach (var capture in captures.Captures)
            {
                Check(capture);
            }
        }

        void OnCapture(object? sender, CapturedExchange capture) => Check(capture);
        void OnSettingsChanged(object? sender, EventArgs e) => CheckAll();
        void OnSharingChanged(object? sender, IReadOnlyList<long> ids)
        {
            foreach (var id in ids)
            {
                if (captures.Find(id, out var capture) == CaptureLookup.Found)
                {
                    Check(capture!);
                }
            }
        }

        captures.Added += OnCapture;
        captures.Updated += OnCapture;
        captures.SharingChanged += OnSharingChanged;
        settings.Changed += OnSettingsChanged;
        try
        {
            CheckAll();
            var finished = await found.Task.WaitAsync(TimeSpan.FromSeconds(request.TimeoutSeconds), cancellationToken);
            return finished is null
                ? new AgentError(AgentErrorCode.AccessOff, AccessOffMessage)
                : await DescribeAsync(finished, DetailOf(finished)!.Value, createRedactor(), cancellationToken);
        }
        catch (TimeoutException)
        {
            if (settings.Current.AgentAccess == AgentAccess.None)
            {
                return new AgentError(AgentErrorCode.AccessOff, AccessOffMessage);
            }

            var inProgress = captures.Captures
                .Where(capture => Matches(capture, filter) && DetailOf(capture) is not null)
                .ToList();
            return new AgentDone(NothingArrived(request, inProgress));
        }
        finally
        {
            captures.Added -= OnCapture;
            captures.Updated -= OnCapture;
            captures.SharingChanged -= OnSharingChanged;
            settings.Changed -= OnSettingsChanged;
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

        if (!proxy.IsRecording)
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
            RequestRule = withHeaders ? RuleRun(capture.RequestRule, "Request rule", redacted.Report) : null,
            ResponseRule = withHeaders ? RuleRun(capture.ResponseRule, "Response rule", redacted.Report) : null,
            Throttle = capture.Throttle,
            Redacted = redacted.Report.Lines()
        };
        return new CaptureDetails(details, CaptureText.Summary(shared, redacted));
    }

    /// <summary>What a rule did, with the names of the headers it changed but not their values.</summary>
    private static AgentRuleRun? RuleRun(CapturedRuleRun? run, string place, RedactionReport report)
    {
        return run is null
            ? null
            : new AgentRuleRun(
                run.ScriptVersion,
                run.Outcome,
                [.. run.Edits.Select(edit => edit.Name).Distinct(StringComparer.OrdinalIgnoreCase)],
                run.ReplacedBodyLength,
                run.Error is not null ? SecretValues.Redact(run.Error, place, report) : null)
            {
                AnsweredWith = run.AnsweredWith
            };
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
        return (request.NewerThan is null || capture.Id > request.NewerThan.Value) &&
            (request.Before is null || capture.Id < request.Before.Value) &&
            (request.Method is not { Length: > 0 } method || string.Equals(capture.Method, method, StringComparison.OrdinalIgnoreCase)) &&
            (request.StatusClass is null || capture.StatusCode / 100 == request.StatusClass.Value) &&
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
            AgentAccess.All => shared is not null && shared.Value > current.AgentDetail ? shared.Value : current.AgentDetail,
            AgentAccess.Shared => shared,
            _ => null
        };
    }
}
