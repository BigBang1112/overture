using System.Net;
using Overture.Contracts.Captures;
using Overture.Contracts.Rules;
using Overture.Proxy.Http;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

[IntegrationTest]
public sealed class RuleAnswerTests
{
    private const int LargeAnswer = 300 * 1024;

    private const string Script = """
        void OnRequest(Request request)
        {
            switch (request.Url.AbsolutePath)
            {
                case "/api/items":
                    request.Respond(200, new Dictionary<string, string> { ["Content-Type"] = "application/json" }, "[1,2,3]");
                    break;
                case "/api/down":
                    request.Respond(503, new Dictionary<string, string> { ["Retry-After"] = "5" }, "down for maintenance");
                    break;
                case "/api/upload":
                    request.Respond(201, null, $"saw {request.Body?.Length.ToString() ?? "no"} body");
                    break;
                case "/api/big":
                    request.Respond(200, null, new byte[300 * 1024]);
                    break;
                case "/framing":
                    request.Headers["X-Seen"] = "1";
                    request.Respond(200, new Dictionary<string, string> { ["Content-Length"] = "1" }, "x");
                    break;
            }
        }
        """;

    [Test]
    public async Task RulesAnswerRequestsWithoutContactingTheServer(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var client = proxy.CreateClient();
        await Assert.That((await proxy.ConfigureRulesAsync(Script, timeout.Token)).Error).IsNull();

        // Nothing listens on the port, so only the rule can answer.
        var down = new UriBuilder("http", "127.0.0.1", ProxyTunnelTests.ClosedPort()).Uri;
        using (var items = await client.GetAsync(new Uri(down, "/api/items"), timeout.Token))
        {
            await Assert.That(items.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(items.Content.Headers.ContentType!.MediaType).IsEqualTo("application/json");
            await Assert.That(await items.Content.ReadAsStringAsync(timeout.Token)).IsEqualTo("[1,2,3]");
        }

        var answered = await proxy.WaitForCaptureAsync(item => item.State == CaptureState.Completed, timeout.Token);
        await Assert.That(answered.StatusCode).IsEqualTo(200);
        await Assert.That(answered.Note).IsEqualTo(HttpForwarder.AnsweredNote);
        await Assert.That(answered.RequestRule!.Outcome).IsEqualTo(RuleOutcome.Applied);
        await Assert.That(answered.RequestRule.AnsweredWith).IsEqualTo(200);
        await Assert.That(answered.Timings.ConnectMilliseconds).IsNull();
        await Assert.That(await CapturedBodies.TextAsync(answered.ResponseBody!)).IsEqualTo("[1,2,3]");

        using (var failing = await client.GetAsync(new Uri(down, "/api/down"), timeout.Token))
        {
            await Assert.That(failing.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
            await Assert.That(failing.Headers.RetryAfter!.Delta).IsEqualTo(TimeSpan.FromSeconds(5));
            await Assert.That(failing.Content.Headers.ContentType!.MediaType).IsEqualTo("text/plain");
        }

        // Bodies too long to pass inline come through the worker's file.
        var big = await client.GetByteArrayAsync(new Uri(down, "/api/big"), timeout.Token);
        await Assert.That(big.Length).IsEqualTo(LargeAnswer);
        var bigCapture = await proxy.WaitForCaptureAsync(
            item => item.Url.EndsWith("/api/big", StringComparison.Ordinal) && item.State == CaptureState.Completed,
            timeout.Token);
        await Assert.That(bigCapture.ResponseBody!.Length).IsEqualTo(LargeAnswer);
    }

    [Test]
    public async Task AnsweredConnectionsCarryTheNextRequestOrCloseForClientsAwaitingContinue(
        CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        await Assert.That((await proxy.ConfigureRulesAsync(Script, timeout.Token)).Error).IsNull();
        var authority = $"127.0.0.1:{ProxyTunnelTests.ClosedPort()}";

        // A chunked body isn't offered to rules, so the proxy reads it after the answer to keep the connection usable.
        using (var raw = await RawHttp.ConnectAsync(proxy.Listening.Port, timeout.Token))
        {
            await raw.SendAsync(
                $"POST http://{authority}/api/upload HTTP/1.1\r\nHost: {authority}\r\nTransfer-Encoding: chunked\r\n\r\n" +
                "5\r\nhello\r\n0\r\n\r\n" +
                $"GET http://{authority}/api/items HTTP/1.1\r\nHost: {authority}\r\nConnection: close\r\n\r\n",
                timeout.Token);
            var both = await raw.ReadToEndAsync(timeout.Token);
            await Assert.That(both).StartsWith("HTTP/1.1 201 Created\r\n");
            await Assert.That(both).Contains("saw no body");
            await Assert.That(both).Contains("HTTP/1.1 200 OK\r\n");
            await Assert.That(both).EndsWith("[1,2,3]");
        }

        var upload = await proxy.WaitForCaptureAsync(
            item => item.Method == "POST" && item.State == CaptureState.Completed, timeout.Token);
        await Assert.That(await CapturedBodies.TextAsync(upload.RequestBody!)).IsEqualTo("hello");

        // A client waiting for 100 Continue gets the answer at once, and the connection closes.
        using (var raw = await RawHttp.ConnectAsync(proxy.Listening.Port, timeout.Token))
        {
            await raw.SendAsync(
                $"POST http://{authority}/api/upload HTTP/1.1\r\nHost: {authority}\r\nContent-Length: 5\r\n" +
                "Expect: 100-continue\r\n\r\n",
                timeout.Token);
            var answer = await raw.ReadToEndAsync(timeout.Token);
            await Assert.That(answer).StartsWith("HTTP/1.1 201 Created\r\n");
            await Assert.That(answer).Contains("Connection: close\r\n");
        }
    }

    [Test]
    public async Task AnAnswerOvertureCantSendLetsTheRequestThrough(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var client = proxy.CreateClient();
        await Assert.That((await proxy.ConfigureRulesAsync(Script, timeout.Token)).Error).IsNull();

        var body = await client.GetStringAsync(origin.Http("/framing"), timeout.Token);

        await Assert.That(body).IsEqualTo("ok");
        var capture = await proxy.WaitForCaptureAsync(item => item.State == CaptureState.Completed, timeout.Token);
        await Assert.That(capture.RequestRule!.Outcome).IsEqualTo(RuleOutcome.InvalidEdit);
        await Assert.That(capture.RequestRule.AnsweredWith).IsNull();
        await Assert.That(capture.RequestRule.Error!).Contains("Content-Length");
        await Assert.That(capture.RequestHeaders.Any(header => header.Name == "X-Seen")).IsFalse();
        await Assert.That(capture.Note).IsNull();
    }

    private static CancellationTokenSource Timeout(CancellationToken cancellationToken)
    {
        // Starting the worker and compiling with Roslyn takes a few seconds, more on a busy machine.
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        return timeout;
    }
}
