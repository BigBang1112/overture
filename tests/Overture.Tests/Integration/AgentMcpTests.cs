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
        var settingsFile = Path.Combine(OvertureDirectories.Data, "settings.json");
        await File.WriteAllTextAsync(
            settingsFile,
            JsonSerializer.Serialize(new { proxyPort = DesktopTests.FreePort(), agentAccess = "All", agentDetail = "HeadersAndBodies" }),
            timeout.Token);

        await using var client = await McpClient.CreateAsync(
            new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = "overture",
                Command = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "overture.exe" : "overture"),
                Arguments = ["mcp"],
                EnvironmentVariables = new Dictionary<string, string?>
                {
                    [OvertureDirectories.DataOverrideVariable] = OvertureDirectories.Data
                }
            }),
            cancellationToken: timeout.Token);

        // Every tool is read-only, and without the app the helper says so instead of failing.
        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        await Assert.That(tools.Select(tool => tool.Name))
            .IsEquivalentTo(["get_capture_status", "list_captures", "get_capture"]);
        await Assert.That(tools.All(tool => tool.ProtocolTool.Annotations?.ReadOnlyHint == true)).IsTrue();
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
            await Assert.That(Text(status)).Contains("Agents can see: all captures (headers and text bodies)");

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

            // Turning access off in Settings applies to the agent's next call.
            DesktopTests.Find<RadioButton>(window, "AgentAccessNone").IsChecked = true;
            var refused = await CallAsync(client, "list_captures", [], cancellationToken);
            await Assert.That(refused.IsError).IsTrue();
            await Assert.That(Text(refused)).Contains("Settings → Agents");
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
