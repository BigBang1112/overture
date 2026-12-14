using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Overture.Contracts;
using Overture.Contracts.Captures;
using AvaloniaEdit;
using Overture.Desktop.Capture;
using Overture.Desktop.Rules;
using Overture.Desktop.Sharing;
using Overture.Desktop.Views;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

[IntegrationTest]
[NotInParallel(DesktopTests.Key)]
public sealed class AgentMcpTests
{
    private const string BearerToken = "s3cr3t-b34r3r-t0k3n";
    private const string Password = "pa55w0rd";

    [Test]
    public async Task AgentReadsRedactedCapturesThroughTheHelperUntilAccessIsTurnedOff(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(120));
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        DesktopTests.UseFreshSettings();
        await File.WriteAllTextAsync(
            Path.Combine(OvertureDirectories.Data, "settings.json"),
            JsonSerializer.Serialize(new { proxyPort = DesktopTests.FreePort(), agentAccess = "All", agentDetail = "HeadersAndBodies" }),
            timeout.Token);

        await using var client = await StartHelperAsync(timeout.Token);

        // Five tools only read, and without the app the helper says so instead of failing.
        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        await Assert.That(tools.Select(tool => tool.Name)).IsEquivalentTo([
            "get_capture_status", "list_captures", "get_capture", "wait_for_capture", "set_recording", "show_capture",
            "get_rules", "propose_rules", "set_slow_network"
        ]);
        var hostsSchema = tools.Single(tool => tool.Name == "set_slow_network").ProtocolTool.InputSchema
            .GetProperty("properties").GetProperty("hosts");
        await Assert.That(hostsSchema.GetRawText()).Contains("\"latencyMs\"");
        await Assert.That(tools.Where(tool => tool.ProtocolTool.Annotations?.ReadOnlyHint == true).Select(tool => tool.Name))
            .IsEquivalentTo(["get_capture_status", "list_captures", "get_capture", "wait_for_capture", "get_rules"]);
        var offline = await client.CallToolAsync("get_capture_status", cancellationToken: timeout.Token);
        await Assert.That(offline.IsError).IsTrue();
        await Assert.That(Text(offline)).Contains("isn't running");

        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        try
        {
            await session.Dispatch(() => VerifyAsync(client, origin, timeout.Token), timeout.Token);
        }
        finally
        {
            await Task.Run(session.Dispose, CancellationToken.None).ConfigureAwait(false);
        }
    }

    [Test]
    public async Task AgentSeesOnlySharedRequestsAndControlsRecordingWhenAllowed(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(120));
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        DesktopTests.UseFreshSettings();
        await File.WriteAllTextAsync(
            Path.Combine(OvertureDirectories.Data, "settings.json"),
            JsonSerializer.Serialize(new { proxyPort = DesktopTests.FreePort(), agentControl = true }),
            timeout.Token);
        await using var client = await StartHelperAsync(timeout.Token);

        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        try
        {
            await session.Dispatch(() => VerifySharingAsync(client, origin, timeout.Token), timeout.Token);
        }
        finally
        {
            await Task.Run(session.Dispose, CancellationToken.None).ConfigureAwait(false);
        }
    }

    [Test]
    public async Task AgentProposesRulesThatRunOnlyOnceTheUserAppliesThem(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(120));
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        DesktopTests.UseFreshSettings();
        await File.WriteAllTextAsync(
            Path.Combine(OvertureDirectories.Data, "settings.json"),
            JsonSerializer.Serialize(new
            {
                proxyPort = DesktopTests.FreePort(),
                agentAccess = "All",
                agentDetail = "Headers",
                agentRules = true,
                rulesEnabled = true
            }),
            timeout.Token);
        await using var client = await StartHelperAsync(timeout.Token);

        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        try
        {
            await session.Dispatch(() => VerifyRulesAsync(client, origin, timeout.Token), timeout.Token);
        }
        finally
        {
            await Task.Run(session.Dispose, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task<bool> VerifyRulesAsync(McpClient client, LoopbackOrigin origin, CancellationToken cancellationToken)
    {
        const string script = """
            void OnRequest(Request request)
            {
                if (request.Url.AbsolutePath == "/header")
                {
                    request.Headers["X-Name"] = "from the agent";
                }
            }
            """;
        var window = new MainWindow(new FakeCertificateTrust());
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.TrySetResult();
        var model = window.Model;
        var captures = model.Captures;
        var rules = window.Model.Rules;
        window.Show();
        try
        {
            await WaitUntilAsync(() => rules.StatusText == "Running version 1", cancellationToken);
            var read = await CallAsync(client, "get_rules", [], cancellationToken);
            await Assert.That(Text(read)).Contains("Run rules: on").And.Contains("void OnResponse(Response response)");
            await Assert.That(read.StructuredContent!.Value.GetProperty("apiReference").GetString()).Contains("Headers");

            // A script that doesn't compile goes back to the agent, not to the user.
            var broken = await CallAsync(client, "propose_rules", new Dictionary<string, object?>
            {
                ["script"] = "void OnRequest(Request request) { request.Nope(); }",
                ["summary"] = "Broken."
            }, cancellationToken);
            await Assert.That(broken.IsError).IsTrue();
            await Assert.That(Text(broken)).Contains("doesn't compile");
            await Assert.That(rules.HasProposal).IsFalse();

            var proposed = await CallAsync(client, "propose_rules", new Dictionary<string, object?>
            {
                ["script"] = script,
                ["summary"] = "Sets X-Name on requests to /header."
            }, cancellationToken);
            await Assert.That(proposed.IsError).IsNotEqualTo(true);
            await Assert.That(model.Notice).Contains("Rules tab");

            // Until the user applies it, the saved script keeps running.
            await Assert.That(await EchoedNameAsync(model, origin, cancellationToken)).IsEqualTo("original");

            DesktopTests.Find<TabControl>(window, "WorkspaceTabs").SelectedItem = DesktopTests.Find<TabItem>(window, "RulesTab");
            window.UpdateLayout();
            await Assert.That(DesktopTests.Find<TextBlock>(window, "ProposalText").Text).Contains("Sets X-Name");
            DesktopTests.Click(window, "ReviewProposalButton");
            await WaitUntilAsync(() => window.OwnedWindows.OfType<RulesProposalDialog>().Any(), cancellationToken);
            var dialog = window.OwnedWindows.OfType<RulesProposalDialog>().Single();
            var diff = (IEnumerable<DiffLine>)DesktopTests.Find<ItemsControl>(dialog, "DiffList").ItemsSource!;
            await Assert.That(diff.Any(line => line.Display == "+         request.Headers[\"X-Name\"] = \"from the agent\";")).IsTrue();
            DesktopTests.Click(dialog, "ApplyProposalButton");

            await WaitUntilAsync(() => rules.StatusText == "Running version 2", cancellationToken);
            await Assert.That(DesktopTests.Find<TextEditor>(window, "ScriptEditor").Text).IsEqualTo(script);
            await Assert.That(await EchoedNameAsync(model, origin, cancellationToken)).IsEqualTo("from the agent");

            var after = await CallAsync(client, "get_rules", [], cancellationToken);
            await Assert.That(Text(after)).Contains("Your last proposal: applied by the user");
            var traced = await CallAsync(client, "get_capture",
                new Dictionary<string, object?> { ["id"] = captures.Requests[^1].Capture.Id }, cancellationToken);
            await Assert.That(Text(traced)).Contains("Request rule: script version 2, Applied; headers changed: X-Name");
        }
        finally
        {
            window.Close();
        }

        await closed.Task.WaitAsync(cancellationToken);
        return true;
    }

    /// <summary>Sends a request with X-Name through the proxy and returns the value the origin received.</summary>
    private static async Task<string> EchoedNameAsync(
        MainViewModel model, LoopbackOrigin origin, CancellationToken cancellationToken)
    {
        var captures = model.Captures;
        var before = captures.Requests.Count;
        using var handler = new SocketsHttpHandler { Proxy = new WebProxy(new Uri(model.Proxy.ProxyAddress!), BypassOnLocal: false) };
        using var http = new HttpClient(handler, disposeHandler: false);
        using var request = new HttpRequestMessage(HttpMethod.Get, origin.Http("/header"));
        request.Headers.Add(LoopbackOrigin.EchoedHeader, "original");
        using var response = await http.SendAsync(request, cancellationToken);
        var echoed = await response.Content.ReadAsStringAsync(cancellationToken);
        await WaitUntilAsync(() => captures.Requests.Count > before && captures.Requests[^1].Capture.State == CaptureState.Completed, cancellationToken);
        return echoed;
    }

    private static async Task<bool> VerifySharingAsync(McpClient client, LoopbackOrigin origin, CancellationToken cancellationToken)
    {
        var window = new MainWindow(new FakeCertificateTrust());
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.TrySetResult();
        var model = window.Model;
        var captures = model.Captures;
        window.Show();
        try
        {
            await WaitUntilAsync(() => model.Proxy.ProxyAddress is not null, cancellationToken);
            using (var handler = new SocketsHttpHandler { Proxy = new WebProxy(new Uri(model.Proxy.ProxyAddress!), BypassOnLocal: false) })
            using (var http = new HttpClient(handler, disposeHandler: false))
            {
                (await http.GetAsync(origin.Http("/sample"), cancellationToken)).Dispose();
                (await http.GetAsync(origin.Http("/header"), cancellationToken)).Dispose();
            }

            await WaitUntilAsync(() => captures.Requests.Count(item => item.Capture.State == CaptureState.Completed) == 2, cancellationToken);
            var shared = captures.Requests.Single(item => item.Url.EndsWith("/sample", StringComparison.Ordinal));
            var other = captures.Requests.Single(item => item != shared);
            var list = DesktopTests.Find<ListBox>(window, "RequestList");
            list.SelectedItem = shared;
            window.UpdateLayout();

            // Sharing previews what agents get, and turns on access to shared requests when agents could see nothing.
            DesktopTests.Click(window, "ShareCaptureButton");
            await WaitUntilAsync(() => window.OwnedWindows.OfType<ShareDialog>().Any(), cancellationToken);
            var dialog = window.OwnedWindows.OfType<ShareDialog>().Single();
            await Assert.That(DesktopTests.Find<StackPanel>(dialog, "AccessOffPanel").IsVisible).IsTrue();
            DesktopTests.Find<RadioButton>(dialog, "ShareHeaders").IsChecked = true;
            var preview = DesktopTests.Find<TextBox>(dialog, "PreviewBox");
            await WaitUntilAsync(() => preview.Text?.Contains("Host: ", StringComparison.Ordinal) == true, cancellationToken);
            DesktopTests.Click(dialog, "ConfirmShareButton");
            await WaitUntilAsync(() => shared.IsShared, cancellationToken);
            await Assert.That(shared.SharedDetail).IsEqualTo(Contracts.Agents.AgentDetail.Headers);

            var status = await CallAsync(client, "get_capture_status", [], cancellationToken);
            await Assert.That(Text(status)).Contains("Agents can see: only requests the user shares");
            var listed = await CallAsync(client, "list_captures", [], cancellationToken);
            var ids = listed.StructuredContent!.Value.GetProperty("captures").EnumerateArray()
                .Select(capture => capture.GetProperty("id").GetInt64()).ToArray();
            await Assert.That(ids).IsEquivalentTo([shared.Capture.Id]);
            var hidden = await CallAsync(client, "get_capture", new Dictionary<string, object?> { ["id"] = other.Capture.Id }, cancellationToken);
            await Assert.That(Text(hidden)).Contains("isn't shared");

            // With control allowed, the agent selects the shared request and pauses and resumes recording.
            list.SelectedItem = other;
            var shown = await CallAsync(client, "show_capture", new Dictionary<string, object?> { ["id"] = shared.Capture.Id }, cancellationToken);
            await Assert.That(shown.IsError).IsNotEqualTo(true);
            await Assert.That(captures.SelectedRequest).IsEqualTo(shared);
            var paused = await CallAsync(client, "set_recording", new Dictionary<string, object?> { ["recording"] = false }, cancellationToken);
            await Assert.That(Text(paused)).StartsWith("Recording is paused.");
            await Assert.That(model.Proxy.IsRecording).IsFalse();
            await CallAsync(client, "set_recording", new Dictionary<string, object?> { ["recording"] = true }, cancellationToken);
            await Assert.That(model.Proxy.IsRecording).IsTrue();
            await Assert.That(model.Agents.Activity[0].Text).IsEqualTo("Resumed recording");

            // The agent slows the network down for all hosts but one, and the toolbar shows it.
            var slow = await CallAsync(client, "set_slow_network", new Dictionary<string, object?>
            {
                ["on"] = true,
                ["latencyMs"] = 600,
                ["hosts"] = new[] { new Dictionary<string, object?> { ["host"] = "localhost" } }
            }, cancellationToken);
            await Assert.That(Text(slow)).StartsWith("The slow network is on. All hosts: 600 ms latency. localhost: full speed.");
            window.UpdateLayout();
            await Assert.That(DesktopTests.Find<Button>(window, "ThrottlingIndicator").IsEffectivelyVisible).IsTrue();
            var slowStatus = await CallAsync(client, "get_capture_status", [], cancellationToken);
            await Assert.That(Text(slowStatus)).Contains("Slow network: on; all hosts 600 ms latency; localhost full speed");
            using (var handler = new SocketsHttpHandler { Proxy = new WebProxy(new Uri(model.Proxy.ProxyAddress!), BypassOnLocal: false) })
            using (var http = new HttpClient(handler, disposeHandler: false))
            {
                var watch = Stopwatch.StartNew();
                var request = Task.Run(() => http.GetAsync(origin.Http("/json"), cancellationToken), cancellationToken);
                await WaitUntilAsync(() => request.IsCompleted, cancellationToken);
                (await request).Dispose();
                await Assert.That(watch.ElapsedMilliseconds).IsGreaterThanOrEqualTo(550);
            }

            await WaitUntilAsync(
                () => captures.Requests.Any(item => item.Url.EndsWith("/json", StringComparison.Ordinal) &&
                    item.Capture.State == CaptureState.Completed),
                cancellationToken);
            var throttled = captures.Requests.Single(item => item.Url.EndsWith("/json", StringComparison.Ordinal));
            await Assert.That(throttled.Capture.Throttle?.Limits.LatencyMilliseconds).IsEqualTo(600);
            var off = await CallAsync(client, "set_slow_network", new Dictionary<string, object?> { ["on"] = false }, cancellationToken);
            await Assert.That(Text(off)).StartsWith("The slow network is off");
            await Assert.That(model.Throttling.IsEnabled).IsFalse();
            await Assert.That(model.Agents.Activity[0].Text).IsEqualTo("Turned the slow network off");

            // Stopping sharing hides the request again.
            captures.Commands!.StopSharing.Execute(null);
            var empty = await CallAsync(client, "list_captures", [], cancellationToken);
            await Assert.That(Text(empty)).IsEqualTo("No captured requests match.");
        }
        finally
        {
            window.Close();
        }

        await closed.Task.WaitAsync(cancellationToken);
        return true;
    }

    private static string HelperPath =>
        Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "overture.exe" : "overture");

    private static Task<McpClient> StartHelperAsync(CancellationToken cancellationToken)
    {
        return McpClient.CreateAsync(
            new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = "overture",
                Command = HelperPath,
                Arguments = ["mcp"],
                EnvironmentVariables = new Dictionary<string, string?>
                {
                    [OvertureDirectories.DataOverrideVariable] = OvertureDirectories.Data
                }
            }),
            cancellationToken: cancellationToken);
    }

    private static async Task<bool> VerifyAsync(McpClient client, LoopbackOrigin origin, CancellationToken cancellationToken)
    {
        var window = new MainWindow(new FakeCertificateTrust());
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.TrySetResult();
        var model = window.Model;
        var captures = model.Captures;
        window.Show();
        try
        {
            await WaitUntilAsync(() => model.Proxy.ProxyAddress is not null, cancellationToken);
            using (var handler = new SocketsHttpHandler { Proxy = new WebProxy(new Uri(model.Proxy.ProxyAddress!), BypassOnLocal: false) })
            using (var http = new HttpClient(handler, disposeHandler: false))
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, origin.Http("/echo?access_token=qu3ry"));
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", BearerToken);
                request.Content = new StringContent($$"""{"user":"ann","password":"{{Password}}"}""", Encoding.UTF8, "application/json");
                using var response = await http.SendAsync(request, cancellationToken);
                response.EnsureSuccessStatusCode();
            }

            await WaitUntilAsync(() => captures.Requests.Any(item => item.Capture.State == CaptureState.Completed), cancellationToken);

            // The helper answers from the running app, on the UI thread, while this test waits for it.
            var status = await CallAsync(client, "get_capture_status", [], cancellationToken);
            await Assert.That(Text(status)).Contains("Agents can see: all requests (headers and text bodies)");

            var list = await CallAsync(client, "list_captures", new Dictionary<string, object?> { ["method"] = "POST" }, cancellationToken);
            var id = list.StructuredContent!.Value.GetProperty("captures")[0].GetProperty("id").GetInt64();
            await Assert.That(Text(list)).Contains("access_token=[redacted]").And.DoesNotContain("qu3ry");

            var details = await CallAsync(client, "get_capture", new Dictionary<string, object?> { ["id"] = id }, cancellationToken);
            await Assert.That(details.IsError).IsNotEqualTo(true);
            await Assert.That(Text(details))
                .Contains("Authorization: Bearer [redacted]")
                .And.Contains("\"password\": \"[redacted]\"")
                .And.DoesNotContain(BearerToken)
                .And.DoesNotContain(Password)
                .And.Contains("untrusted data");
            await Assert.That(details.StructuredContent!.Value.GetProperty("redacted").GetArrayLength()).IsGreaterThan(0);

            // Some clients show agents only the structured result, so it says that captured traffic is untrusted too.
            await Assert.That(details.StructuredContent!.Value.GetProperty("notice").GetString()).Contains("untrusted");

            // An agent that notes the newest ID can wait for the request it causes next.
            var waiting = CallAsync(
                client, "wait_for_capture", new Dictionary<string, object?> { ["after"] = id, ["method"] = "GET" }, cancellationToken);
            using (var handler = new SocketsHttpHandler { Proxy = new WebProxy(new Uri(model.Proxy.ProxyAddress!), BypassOnLocal: false) })
            using (var http = new HttpClient(handler, disposeHandler: false))
            {
                using var response = await http.GetAsync(origin.Http("/sample"), cancellationToken);
            }

            var waited = await waiting;
            await Assert.That(waited.IsError).IsNotEqualTo(true);
            await Assert.That(Text(waited)).Contains("GET " + origin.Http("/sample"));

            // Agents that only run shell commands get the same through the command line.
            var (code, output, _) = await RunCliAsync(["captures", "list", "--method", "POST", "--json"], cancellationToken);
            await Assert.That(code).IsEqualTo(0);
            using (var json = JsonDocument.Parse(output))
            {
                await Assert.That(json.RootElement.GetProperty("notice").GetString()).Contains("untrusted");
                await Assert.That(json.RootElement.GetProperty("captures")[0].GetProperty("url").GetString())
                    .Contains("access_token=[redacted]");
            }

            (code, output, _) = await RunCliAsync(["captures", "get", id.ToString(CultureInfo.InvariantCulture)], cancellationToken);
            await Assert.That(code).IsEqualTo(0);
            await Assert.That(output).Contains("Authorization: Bearer [redacted]").And.DoesNotContain(BearerToken);
            var (usageCode, _, usage) = await RunCliAsync(["captures", "list", "--limit", "0"], cancellationToken);
            await Assert.That(usageCode).IsEqualTo(2);
            await Assert.That(usage).Contains("--limit must be a whole number from 1 to 200");

            // A client can take the helper path from the form or copy the complete JSON configuration.
            var workspace = DesktopTests.Find<TabControl>(window, "WorkspaceTabs");
            workspace.SelectedItem = DesktopTests.Find<TabItem>(workspace, "SettingsTab");
            window.UpdateLayout();
            var clipboard = window.Clipboard!;
            DesktopTests.Click(window, "CopyHelperPathButton");
            Dispatcher.UIThread.RunJobs();
            await Assert.That(await clipboard.TryGetTextAsync()).IsEqualTo(HelperPath);

            var jsonSetup = DesktopTests.Find<Expander>(window, "McpJsonExpander");
            jsonSetup.IsExpanded = true;
            window.UpdateLayout();
            DesktopTests.Click(window, "CopyJsonSetupButton");
            Dispatcher.UIThread.RunJobs();
            using (var config = JsonDocument.Parse((await clipboard.TryGetTextAsync())!))
            {
                var server = config.RootElement.GetProperty("mcpServers").GetProperty("overture");
                await Assert.That(server.GetProperty("command").GetString()).IsEqualTo(HelperPath);
                await Assert.That(server.GetProperty("args")[0].GetString()).IsEqualTo("mcp");
            }

            // Turning access off in Settings applies to the agent's next call.
            DesktopTests.Find<RadioButton>(window, "AgentAccessNone").IsChecked = true;
            var refused = await CallAsync(client, "list_captures", [], cancellationToken);
            await Assert.That(refused.IsError).IsTrue();
            await Assert.That(Text(refused)).Contains("Settings → Agents");
            var (refusedCode, _, refusal) = await RunCliAsync(["captures", "list"], cancellationToken);
            await Assert.That(refusedCode).IsEqualTo(1);
            await Assert.That(refusal).Contains("Settings → Agents");
        }
        finally
        {
            window.Close();
        }

        await closed.Task.WaitAsync(cancellationToken);
        return true;
    }

    /// <summary>Calls a tool off the UI thread, which the desktop needs free to answer, and waits for the result.</summary>
    private static async Task<CallToolResult> CallAsync(
        McpClient client, string tool, Dictionary<string, object?> arguments, CancellationToken cancellationToken)
    {
        var call = Task.Run(() => client.CallToolAsync(tool, arguments, cancellationToken: cancellationToken).AsTask(), cancellationToken);
        await WaitUntilAsync(() => call.IsCompleted, cancellationToken);
        return await call;
    }

    /// <summary>Runs the overture command line; the desktop answers it on the UI thread while this awaits.</summary>
    private static async Task<(int ExitCode, string Output, string Error)> RunCliAsync(
        string[] arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(HelperPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment[OvertureDirectories.DataOverrideVariable] = OvertureDirectories.Data;
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        return (process.ExitCode, await output, await error);
    }

    private static string Text(CallToolResult result)
    {
        return string.Join('\n', result.Content.OfType<TextContentBlock>().Select(block => block.Text));
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken cancellationToken)
    {
        while (!condition())
        {
            await Task.Delay(20, cancellationToken);
        }

        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background, cancellationToken);
    }
}
