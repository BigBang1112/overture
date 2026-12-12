using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Overture.Contracts;
using Overture.Contracts.Captures;
using Overture.Desktop.Capture;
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

        // Four tools only read, and without the app the helper says so instead of failing.
        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        await Assert.That(tools.Select(tool => tool.Name))
            .IsEquivalentTo(["get_capture_status", "list_captures", "get_capture", "wait_for_capture", "set_recording", "show_capture"]);
        await Assert.That(tools.Where(tool => tool.ProtocolTool.Annotations?.ReadOnlyHint == true).Select(tool => tool.Name))
            .IsEquivalentTo(["get_capture_status", "list_captures", "get_capture", "wait_for_capture"]);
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

    private static async Task<bool> VerifySharingAsync(McpClient client, LoopbackOrigin origin, CancellationToken cancellationToken)
    {
        var window = new MainWindow(new FakeCertificateTrust());
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.TrySetResult();
        var captures = (CaptureViewModel)window.DataContext!;
        window.Show();
        try
        {
            await WaitUntilAsync(() => captures.ProxyAddress is not null, cancellationToken);
            using (var handler = new SocketsHttpHandler { Proxy = new WebProxy(new Uri(captures.ProxyAddress!), BypassOnLocal: false) })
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
            await Assert.That(captures.IsRecording).IsFalse();
            await CallAsync(client, "set_recording", new Dictionary<string, object?> { ["recording"] = true }, cancellationToken);
            await Assert.That(captures.IsRecording).IsTrue();
            await Assert.That(captures.Agents!.Activity[0].Text).IsEqualTo("Resumed recording");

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
        var captures = (CaptureViewModel)window.DataContext!;
        window.Show();
        try
        {
            await WaitUntilAsync(() => captures.ProxyAddress is not null, cancellationToken);
            using (var handler = new SocketsHttpHandler { Proxy = new WebProxy(new Uri(captures.ProxyAddress!), BypassOnLocal: false) })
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
            using (var handler = new SocketsHttpHandler { Proxy = new WebProxy(new Uri(captures.ProxyAddress!), BypassOnLocal: false) })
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
