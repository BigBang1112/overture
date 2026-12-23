using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Overture.Contracts.Agents;
using Overture.Contracts.Ipc;
using Overture.Contracts.Throttling;

namespace Overture.Cli;

/// <summary>
/// The tools agents call, each answered by the running desktop. The SDK builds their input schemas from the typed
/// parameters; the tools build their own results, so agents read text written for them.
/// </summary>
internal static class OvertureTools
{
    private static readonly JsonSerializerOptions ArgumentOptions = CreateArgumentOptions();

    public static IReadOnlyList<McpServerTool> All { get; } =
    [
        Create(GetCaptureStatusAsync, "get_capture_status", "Get Overture status", readOnly: true),
        Create(ListCapturesAsync, "list_captures", "List captured requests", readOnly: true),
        Create(GetCaptureAsync, "get_capture", "Get a captured request", readOnly: true),
        Create(WaitForCaptureAsync, "wait_for_capture", "Wait for a captured request", readOnly: true),
        Create(SetRecordingAsync, "set_recording", "Pause or resume recording", readOnly: false),
        Create(ShowCaptureAsync, "show_capture", "Show a request in Overture", readOnly: false),
        Create(GetRulesAsync, "get_rules", "Get the rules script", readOnly: true),
        Create(ProposeRulesAsync, "propose_rules", "Propose a rules script", readOnly: false),
        Create(SetSlowNetworkAsync, "set_slow_network", "Simulate a slow network", readOnly: false)
    ];

    [Description(
        "Reports whether Overture's proxy is listening and on which address, whether it is recording, whether HTTPS " +
        "inspection is on, whether the slow network is on and its limits, which captured requests the user lets " +
        "agents see, and whether agents may control recording and the slow network.")]
    private static async Task<CallToolResult> GetCaptureStatusAsync(CancellationToken cancellationToken)
    {
        return await AgentClient.SendAsync(new GetStatusRequest(), cancellationToken) switch
        {
            AgentStatus status => Result(AgentResults.Status(status), AgentResults.StatusJson(status)),
            var other => Failure(other)
        };
    }

    [Description(
        "Lists HTTP requests Overture captured that the user lets agents see, newest first, with redacted URLs. Filter " +
        "by host, status class, or method. Pass newerThan to get only requests after an ID you saw, and before with the " +
        "previous result's nextBefore for the next page. Use get_capture for details. " + AgentResults.Untrusted)]
    private static async Task<CallToolResult> ListCapturesAsync(
        [Description("Only requests to this host, such as api.example.com.")] string? host = null,
        [Description("Only responses of this class, as in 4 for 4xx.")][Range(1, 5)] int? statusClass = null,
        [Description("Only this HTTP method, such as POST.")] string? method = null,
        [Description("Only requests with a greater ID.")] long? newerThan = null,
        [Description("Only requests with a smaller ID: the nextBefore of the previous page.")] long? before = null,
        [Description("The most requests to return.")][Range(1, ListCapturesRequest.MaxLimit)] int limit = ListCapturesRequest.DefaultLimit,
        CancellationToken cancellationToken = default)
    {
        var request = new ListCapturesRequest
        {
            Host = host,
            StatusClass = statusClass,
            Method = method,
            NewerThan = newerThan,
            Before = before,
            Limit = limit
        };
        return await AgentClient.SendAsync(request, cancellationToken) switch
        {
            CaptureList list => Result(AgentResults.List(list), AgentResults.ListJson(list)),
            var other => Failure(other)
        };
    }

    [Description(
        "Gets one captured request and its response by ID, in as much detail as the user shares: a summary, headers, " +
        "or headers and text bodies up to 16 KB. Secrets are redacted, and the result lists what was. " + AgentResults.Untrusted)]
    private static async Task<CallToolResult> GetCaptureAsync(
        [Description("The request's ID from list_captures.")] long id, CancellationToken cancellationToken = default)
    {
        return await AgentClient.SendAsync(new GetCaptureRequest(id), cancellationToken) switch
        {
            CaptureDetails details => Result(AgentResults.Details(details), AgentResults.DetailsJson(details)),
            var other => Failure(other)
        };
    }

    [Description(
        "Waits for the next request Overture captures that matches the filters and that the user lets agents see, and " +
        "returns it as get_capture does once it has finished. Use it after making an app send a request, such as by " +
        "running a test. By default only requests newer than the newest one at the time of the call count, so if the " +
        "request may already have been sent, first note the newest ID with list_captures (limit 1) and pass it as " +
        "after. When the user shares only some requests, a new one counts once the user shares it. " +
        AgentResults.Untrusted)]
    private static async Task<CallToolResult> WaitForCaptureAsync(
        [Description("Only requests to this host, such as api.example.com.")] string? host = null,
        [Description("Only responses of this class, as in 4 for 4xx.")][Range(1, 5)] int? statusClass = null,
        [Description("Only this HTTP method, such as POST.")] string? method = null,
        [Description("Only requests with a greater ID. By default, those newer than the newest one at the time of the call.")] long? after = null,
        [Description("How many seconds to wait.")][Range(1, WaitForCaptureRequest.MaxTimeoutSeconds)] int timeoutSeconds = WaitForCaptureRequest.DefaultTimeoutSeconds,
        CancellationToken cancellationToken = default)
    {
        var request = new WaitForCaptureRequest
        {
            Host = host,
            StatusClass = statusClass,
            Method = method,
            After = after,
            TimeoutSeconds = timeoutSeconds
        };
        return await AgentClient.SendAsync(request, cancellationToken) switch
        {
            CaptureDetails details => Result(AgentResults.Details(details), AgentResults.DetailsJson(details)),

            // Nothing arriving is an answer, not a failure.
            AgentDone done => new CallToolResult { Content = [new TextContentBlock { Text = done.Message }] },
            var other => Failure(other)
        };
    }

    [Description(
        "Pauses or resumes recording in Overture, as its Pause and Resume buttons do. Traffic still goes through the " +
        "proxy while paused, it just isn't captured. Works only when the user allows agent control.")]
    private static async Task<CallToolResult> SetRecordingAsync(
        [Description("True to record requests, false to pause recording.")] bool recording,
        CancellationToken cancellationToken = default)
    {
        return Done(await AgentClient.SendAsync(new SetRecordingRequest(recording), cancellationToken));
    }

    [Description(
        "Selects a captured request in Overture's window, so the user sees the request you mean. Works only for " +
        "requests agents can see, and only when the user allows agent control.")]
    private static async Task<CallToolResult> ShowCaptureAsync(
        [Description("The request's ID from list_captures.")] long id, CancellationToken cancellationToken = default)
    {
        return Done(await AgentClient.SendAsync(new ShowCaptureRequest(id), cancellationToken));
    }

    [Description(
        "Gets Overture's rules script: C# that the proxy runs for every request and response to change headers and " +
        "bodies while the user has Run rules on. Returns the saved script, whether it runs, its status and problems, " +
        "what the user did with your last proposal, and the script API. Works only when the user allows agents to " +
        "work with rules.")]
    private static async Task<CallToolResult> GetRulesAsync(CancellationToken cancellationToken = default)
    {
        return await AgentClient.SendAsync(new GetRulesRequest(), cancellationToken) switch
        {
            AgentRules rules => Result(AgentResults.Rules(rules), AgentResults.RulesJson(rules)),
            var other => Failure(other)
        };
    }

    [Description(
        "Proposes a new rules script to replace the saved one. Read the current script and the API with get_rules " +
        "first. Overture checks that the script compiles, then shows the user the changes in its Rules tab with your " +
        "summary. Nothing runs until the user applies it. Call get_rules later to see whether the user applied it. " +
        "Works only when the user allows agents to work with rules.")]
    private static async Task<CallToolResult> ProposeRulesAsync(
        [Description("The whole new script, not a fragment or a diff. At most 256 KB.")] string script,
        [Description("What the change does and why, in a sentence or two, for the user deciding whether to apply it. At most 1000 characters.")] string summary,
        CancellationToken cancellationToken = default)
    {
        return Done(await AgentClient.SendAsync(new ProposeRulesRequest(script, summary), cancellationToken));
    }

    [Description(
        "Simulates a slow network in Overture's proxy, to test how an app handles loading states and timeouts. " +
        "Latency is added to each request before it reaches the server. Download and upload limits are shared by all " +
        "connections, as on a real link. A host in hosts gets its own limits instead of those for all hosts, the first " +
        "match winning. A host with no limits stays at full speed. Limits for all hosts change only if latencyMs, " +
        "downloadKbps, or uploadKbps is given, and omitted ones then mean no limit. Hosts, if given, replace every saved " +
        "host. Changes apply from the next request. Turn it off when done: the user's other traffic through Overture " +
        "is slowed too. Typical values: slow 3G is 2000 ms and 400 kbit/s each way, fast 3G is 560 ms, 1600 kbit/s " +
        "down, 750 up. Works only when the user allows agent control.")]
    private static async Task<CallToolResult> SetSlowNetworkAsync(
        [Description("True to slow traffic down, false to go back to full speed. The limits are kept either way.")] bool on,
        [Description("For all hosts: milliseconds added to each request.")][Range(0, NetworkLimits.MaxLatencyMilliseconds)] int? latencyMs = null,
        [Description("For all hosts: the most kilobits per second servers can send.")][Range(0, NetworkLimits.MaxKbps)] int? downloadKbps = null,
        [Description("For all hosts: the most kilobits per second clients can send.")][Range(0, NetworkLimits.MaxKbps)] int? uploadKbps = null,
        [Description("Hosts with their own limits, replacing all saved ones. An empty list removes them. At most 100.")] SlowNetworkHost[]? hosts = null,
        CancellationToken cancellationToken = default)
    {
        var request = new SetSlowNetworkRequest(on)
        {
            AllHosts = latencyMs is null && downloadKbps is null && uploadKbps is null
                ? null
                : new NetworkLimits(latencyMs ?? 0, downloadKbps ?? 0, uploadKbps ?? 0),
            Hosts = hosts?
                .Select(host => new HostLimits(host.Host, new NetworkLimits(host.LatencyMs, host.DownloadKbps, host.UploadKbps)))
                .ToArray()
        };
        return Done(await AgentClient.SendAsync(request, cancellationToken));
    }

    private static McpServerTool Create(Delegate method, string name, string title, bool readOnly)
    {
        return McpServerTool.Create(method, new McpServerToolCreateOptions
        {
            Name = name,
            Title = title,
            ReadOnly = readOnly,
            Destructive = false,
            Idempotent = true,
            OpenWorld = false,
            SerializerOptions = ArgumentOptions
        });
    }

    /// <summary>The generated serializers for arguments, and the SDK's own for its protocol types.</summary>
    private static JsonSerializerOptions CreateArgumentOptions()
    {
        var options = new JsonSerializerOptions(McpJsonUtilities.DefaultOptions)
        {
            TypeInfoResolver = JsonTypeInfoResolver.Combine(
                CliJsonContext.Default, McpJsonUtilities.DefaultOptions.TypeInfoResolver)
        };
        options.MakeReadOnly();
        return options;
    }

    private static CallToolResult Done(AgentReply reply)
    {
        return reply is AgentDone done
            ? new CallToolResult { Content = [new TextContentBlock { Text = done.Message }] }
            : Failure(reply);
    }

    /// <summary>An error the desktop explained, or a reply this helper doesn't expect.</summary>
    private static CallToolResult Failure(AgentReply reply)
    {
        return new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = AgentResults.Problem(reply) }] };
    }

    private static CallToolResult Result(string text, JsonElement structured)
    {
        return new CallToolResult { Content = [new TextContentBlock { Text = text }], StructuredContent = structured };
    }
}
