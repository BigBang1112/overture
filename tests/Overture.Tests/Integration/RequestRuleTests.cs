using System.Net;
using Overture.Contracts.Captures;
using Overture.Contracts.Ipc.Commands;
using Overture.Contracts.Ipc.Events;
using Overture.Contracts.Rules;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

[IntegrationTest]
public sealed class RequestRuleTests
{
    /// <summary>Picks its behavior from the X-Name value the client sends, which the origin's /header echoes back.</summary>
    private const string Script = """
        void OnRequest(Request request)
        {
            switch (request.Headers["X-Name"])
            {
                case "throw":
                    throw new InvalidOperationException("rule failed on purpose");
                case "framing":
                    request.Headers["X-Name"] = "partly edited";
                    request.Headers["Content-Length"] = "5";
                    break;
                case "hang":
                    System.Threading.Thread.Sleep(System.Threading.Timeout.Infinite);
                    break;
                default:
                    request.Headers["X-Name"] = "edited by rule";
                    request.Headers.Add("X-Rule", "version-1");
                    break;
            }
        }
        """;

    [Test]
    public async Task RuleEditsRequestHeadersBeforeForwardingAndStopsWhenTurnedOff(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var client = proxy.CreateClient();

        var loaded = await proxy.ConfigureRulesAsync(Script, timeout.Token);
        await Assert.That(loaded.Error).IsNull();
        await Assert.That(loaded.Enabled).IsTrue();
        await Assert.That(loaded.ActiveVersion).IsEqualTo(1);

        var (echo, capture) = await SendAsync(proxy, client, origin, "original", timeout.Token);
        await Assert.That(echo).IsEqualTo("edited by rule");
        await Assert.That(capture.RequestRule!.Outcome).IsEqualTo(RuleOutcome.Applied);
        await Assert.That(capture.RequestRule.ScriptVersion).IsEqualTo(1);
        await Assert.That(capture.RequestRule.Edits).IsEquivalentTo(new[]
        {
            new HeaderEdit(HeaderEditKind.Set, "X-Name", "edited by rule"),
            new HeaderEdit(HeaderEditKind.Add, "X-Rule", "version-1")
        });
        await Assert.That(capture.RequestHeaders).Contains(new CapturedHeader("X-Name", "edited by rule"));
        await Assert.That(capture.RequestHeaders).Contains(new CapturedHeader("X-Rule", "version-1"));

        var stopped = await proxy.ConfigureRulesAsync(null, timeout.Token);
        await Assert.That(stopped.Enabled).IsFalse();
        (echo, capture) = await SendAsync(proxy, client, origin, "original", timeout.Token);
        await Assert.That(echo).IsEqualTo("original");
        await Assert.That(capture.RequestRule).IsNull();
    }

    [Test]
    public async Task ScriptWithErrorsKeepsThePreviousVersionRunning(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var client = proxy.CreateClient();
        await proxy.ConfigureRulesAsync(Script, timeout.Token);

        var rejected = await proxy.ConfigureRulesAsync(
            "void OnRequest(Request request)\n{\n    request.Headers.Missing();\n}\n", timeout.Token);

        await Assert.That(rejected.Enabled).IsTrue();
        await Assert.That(rejected.ActiveVersion).IsEqualTo(1);
        await Assert.That(rejected.SubmittedVersion).IsEqualTo(2);
        await Assert.That(rejected.Error).Contains("Line 3").And.Contains("Version 1 is still running");
        var error = rejected.Diagnostics.Single(diagnostic => diagnostic.Severity == ScriptDiagnosticSeverity.Error);
        await Assert.That(error.Line).IsEqualTo(3);
        await Assert.That(error.Id).IsEqualTo("CS1061");

        var (echo, capture) = await SendAsync(proxy, client, origin, "original", timeout.Token);
        await Assert.That(echo).IsEqualTo("edited by rule");
        await Assert.That(capture.RequestRule!.ScriptVersion).IsEqualTo(1);
    }

    [Test]
    public async Task PreviousVersionKeepsRunningWhileTheNextOneLoads(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var client = proxy.CreateClient();
        await proxy.ConfigureRulesAsync(Script, timeout.Token);

        // Its top-level code outlasts the rule timeout, so a request that waited for the load would time out.
        await proxy.SendAsync(new ConfigureRules("""
            System.Threading.Thread.Sleep(3000);
            void OnRequest(Request request) => request.Headers["X-Name"] = "version 2";
            """), timeout.Token);
        var (echo, capture) = await SendAsync(proxy, client, origin, "original", timeout.Token);
        await Assert.That(capture.RequestRule!.Outcome).IsEqualTo(RuleOutcome.Applied);
        await Assert.That(capture.RequestRule.ScriptVersion).IsEqualTo(1);
        await Assert.That(echo).IsEqualTo("edited by rule");

        var loaded = await proxy.NextAsync<RulesChanged>(_ => true, timeout.Token);
        await Assert.That(loaded.ActiveVersion).IsEqualTo(2);
        (echo, _) = await SendAsync(proxy, client, origin, "original", timeout.Token);
        await Assert.That(echo).IsEqualTo("version 2");
    }

    [Test]
    public async Task FailedOrInvalidRulesForwardTheOriginalRequest(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var client = proxy.CreateClient();
        await proxy.ConfigureRulesAsync(Script, timeout.Token);

        // The X-Name edit is valid, but it is not applied because the Content-Length edit after it is not.
        var (echo, capture) = await SendAsync(proxy, client, origin, "framing", timeout.Token);
        await Assert.That(echo).IsEqualTo("framing");
        await Assert.That(capture.RequestRule!.Outcome).IsEqualTo(RuleOutcome.InvalidEdit);
        await Assert.That(capture.RequestRule.Error).Contains("Content-Length");
        await Assert.That(capture.RequestHeaders).Contains(new CapturedHeader("X-Name", "framing"));

        (echo, capture) = await SendAsync(proxy, client, origin, "throw", timeout.Token);
        await Assert.That(echo).IsEqualTo("throw");
        await Assert.That(capture.RequestRule!.Outcome).IsEqualTo(RuleOutcome.Failed);
        await Assert.That(capture.RequestRule.Error).Contains("InvalidOperationException: rule failed on purpose");
    }

    [Test]
    public async Task HungRuleTimesOutAndTheWorkerRestartsWithTheSameScript(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var client = proxy.CreateClient();
        await proxy.ConfigureRulesAsync(Script, timeout.Token);

        var (echo, capture) = await SendAsync(proxy, client, origin, "hang", timeout.Token);
        await Assert.That(echo).IsEqualTo("hang");
        await Assert.That(capture.RequestRule!.Outcome).IsEqualTo(RuleOutcome.TimedOut);

        // Requests keep flowing, unedited, while the replacement worker reloads the script.
        while (true)
        {
            (echo, capture) = await SendAsync(proxy, client, origin, "original", timeout.Token);
            if (capture.RequestRule!.Outcome == RuleOutcome.Applied)
            {
                break;
            }

            await Assert.That(echo).IsEqualTo("original");
            await Assert.That(capture.RequestRule.Error).Contains("restarting");
            await Task.Delay(200, timeout.Token);
        }

        await Assert.That(echo).IsEqualTo("edited by rule");
        await Assert.That(capture.RequestRule.ScriptVersion).IsEqualTo(1);
    }

    [Test]
    [Arguments(600)]
    [Arguments(1500)]
    public async Task OversizedRuleEditsAreRejectedAndTheProxyKeepsRunning(int kilobytes, CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var client = proxy.CreateClient();

        // 600 KB fits the worker's reply, but the request's and response's together exceed what one capture can carry
        // to the desktop. 1500 KB is more than the worker can reply with.
        var script = $$"""
            static void Grow(Headers headers)
            {
                // The origin echoes the request's X-Name in its response's X-Name-Echo.
                if ((headers["X-Name"] ?? headers["X-Name-Echo"]) != "grow")
                {
                    return;
                }

                for (var index = 0; index < {{kilobytes}}; index++)
                {
                    headers.Add($"X-Big-{index}", new string('a', 1024));
                }
            }

            void OnRequest(Request request) => Grow(request.Headers);
            void OnResponse(Response response) => Grow(response.Headers);
            """;
        var loaded = await proxy.ConfigureRulesAsync(script, timeout.Token);
        await Assert.That(loaded.Error).IsNull();

        var (echo, capture) = await SendAsync(proxy, client, origin, "grow", timeout.Token);
        await Assert.That(echo).IsEqualTo("grow");
        foreach (var run in new[] { capture.RequestRule!, capture.ResponseRule! })
        {
            await Assert.That(run.Outcome).IsNotEqualTo(RuleOutcome.Applied).And.IsNotEqualTo(RuleOutcome.TimedOut);
            await Assert.That(run.Edits).IsEmpty();
            await Assert.That(run.Error).Contains("too large");
        }

        // The proxy is still serving, and rules still run.
        (echo, capture) = await SendAsync(proxy, client, origin, "small", timeout.Token);
        await Assert.That(echo).IsEqualTo("small");
        await Assert.That(capture.RequestRule!.Outcome).IsEqualTo(RuleOutcome.Applied);
    }

    private static CancellationTokenSource Timeout(CancellationToken cancellationToken)
    {
        // Starting the worker and compiling with Roslyn takes a few seconds, more on a busy machine.
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        return timeout;
    }

    private static async Task<(string Echo, CapturedExchange Capture)> SendAsync(
        ProxyHarness proxy, HttpClient client, LoopbackOrigin origin, string name, CancellationToken cancellationToken)
    {
        var target = origin.Http("/header");
        using var request = new HttpRequestMessage(HttpMethod.Get, target);
        request.Headers.Add(LoopbackOrigin.EchoedHeader, name);
        using var response = await client.SendAsync(request, cancellationToken);
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        var echo = await response.Content.ReadAsStringAsync(cancellationToken);
        var capture = await proxy.WaitForCaptureAsync(
            item => item.Url == target.AbsoluteUri && item.State == CaptureState.Completed, cancellationToken);
        return (echo, capture);
    }
}
