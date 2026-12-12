using System.Net;
using System.Text;
using System.Text.Json;
using Overture.Contracts.Captures;
using Overture.Contracts.Rules;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

[IntegrationTest]
public sealed class RuleBodyTests
{
    private const string Script = """
        void OnRequest(Request request)
        {
            if (request.Url.AbsolutePath == "/echo" && request.HasBody)
            {
                request.BodyText = request.BodyText!.Replace("Overture", "a rule");
            }
        }

        void OnResponse(Response response)
        {
            response.Headers["X-Rule"] = $"{response.StatusCode} body offered: {response.HasBody}";
            if (response.Url.Query == "?rewrite")
            {
                response.BodyText += ", rewritten by a rule";
            }
            else if (response.Url.Query == "?invalid")
            {
                response.BodyText = "never sent";
                response.Headers["Transfer-Encoding"] = "chunked";
            }
        }
        """;

    [Test]
    public async Task RulesReplaceRequestAndResponseBodiesWithMatchingLengths(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var client = proxy.CreateClient();
        var loaded = await proxy.ConfigureRulesAsync(Script, timeout.Token);
        await Assert.That(loaded.Error).IsNull();

        using (var content = new StringContent("{\"name\":\"Overture\"}", Encoding.UTF8, "application/json"))
        using (var response = await client.PostAsync(origin.Http("/echo"), content, timeout.Token))
        {
            using var echoed = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            await Assert.That(echoed.RootElement.GetProperty("received").GetString()).IsEqualTo("{\"name\":\"a rule\"}");
        }

        var echo = await proxy.WaitForCaptureAsync(item => item.Method == "POST" && item.State == CaptureState.Completed, timeout.Token);
        await Assert.That(echo.RequestRule!.ReplacedBodyLength).IsEqualTo(17);
        await Assert.That(echo.RequestRule.BodyOffered).IsTrue();
        await Assert.That(echo.RequestHeaders).Contains(new CapturedHeader("Content-Length", "17"));
        await Assert.That(Encoding.UTF8.GetString(echo.RequestBody!.Preview)).IsEqualTo("{\"name\":\"a rule\"}");

        // Kestrel sends /echo chunked, so its response body is not offered, but its headers still are.
        await Assert.That(echo.ResponseRule!.BodyOffered).IsFalse();
        await Assert.That(echo.ResponseHeaders).Contains(new CapturedHeader("X-Rule", "200 body offered: False"));

        var target = origin.Http("/fixed?rewrite");
        using (var response = await client.GetAsync(target, timeout.Token))
        {
            await Assert.That(response.Headers.GetValues("X-Rule").Single()).IsEqualTo("200 body offered: True");
            await Assert.That(await response.Content.ReadAsStringAsync(timeout.Token))
                .IsEqualTo(LoopbackOrigin.FixedBody + ", rewritten by a rule");
        }

        var rewritten = await proxy.WaitForCaptureAsync(
            item => item.Url == target.AbsoluteUri && item.State == CaptureState.Completed, timeout.Token);
        await Assert.That(rewritten.ResponseRule!.Outcome).IsEqualTo(RuleOutcome.Applied);
        await Assert.That(rewritten.ResponseRule.ReplacedBodyLength).IsEqualTo(LoopbackOrigin.FixedBody.Length + 21);
        await Assert.That(Encoding.UTF8.GetString(rewritten.ResponseBody!.Preview)).EndsWith("rewritten by a rule");
    }

    [Test]
    public async Task InvalidResponseRuleForwardsTheBufferedOriginal(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var client = proxy.CreateClient();
        await proxy.ConfigureRulesAsync(Script, timeout.Token);

        var target = origin.Http("/fixed?invalid");
        using (var response = await client.GetAsync(target, timeout.Token))
        {
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(response.Headers.Contains("X-Rule")).IsFalse();
            await Assert.That(await response.Content.ReadAsStringAsync(timeout.Token)).IsEqualTo(LoopbackOrigin.FixedBody);
        }

        var capture = await proxy.WaitForCaptureAsync(
            item => item.Url == target.AbsoluteUri && item.State == CaptureState.Completed, timeout.Token);
        await Assert.That(capture.ResponseRule!.Outcome).IsEqualTo(RuleOutcome.InvalidEdit);
        await Assert.That(capture.ResponseRule.Error).Contains("Transfer-Encoding").And.Contains("original response");
        await Assert.That(capture.ResponseRule.ReplacedBodyLength).IsNull();

        // A large body with a Content-Length within the limit is buffered and forwarded whole.
        var large = await client.GetByteArrayAsync(origin.Http("/large"), timeout.Token);
        await Assert.That(large.Length).IsEqualTo(LoopbackOrigin.LargeBodySize);
    }

    [Test]
    public async Task RulesRunInsideInspectedHttpsAndSkipBodiesAwaitingContinue(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var root = await proxy.EnableInspectionAsync(timeout.Token);
        using var client = proxy.CreateClient(root);
        await proxy.ConfigureRulesAsync(Script, timeout.Token);

        var target = origin.Https("/fixed?rewrite");
        await Assert.That(await client.GetStringAsync(target, timeout.Token))
            .IsEqualTo(LoopbackOrigin.FixedBody + ", rewritten by a rule");
        var inspected = await proxy.WaitForCaptureAsync(
            item => item.Url == target.AbsoluteUri && item.State == CaptureState.Completed, timeout.Token);
        await Assert.That(inspected.IsInspected).IsTrue();
        await Assert.That(inspected.ResponseRule!.Outcome).IsEqualTo(RuleOutcome.Applied);

        // The client holds the body until the server says 100 Continue, so the proxy must not wait to buffer it.
        using var request = new HttpRequestMessage(HttpMethod.Post, origin.Http("/echo"))
        {
            Content = new StringContent("{\"name\":\"Overture\"}", Encoding.UTF8, "application/json")
        };
        request.Headers.ExpectContinue = true;
        using (var response = await client.SendAsync(request, timeout.Token))
        {
            using var echoed = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            await Assert.That(echoed.RootElement.GetProperty("received").GetString()).IsEqualTo("{\"name\":\"Overture\"}");
        }

        var posted = await proxy.WaitForCaptureAsync(item => item.Method == "POST" && item.State == CaptureState.Completed, timeout.Token);
        await Assert.That(posted.RequestRule!.BodyOffered).IsFalse();
        await Assert.That(posted.RequestRule.Outcome).IsEqualTo(RuleOutcome.Applied);
        await Assert.That(posted.RequestRule.ReplacedBodyLength).IsNull();
    }

    private static CancellationTokenSource Timeout(CancellationToken cancellationToken)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        return timeout;
    }
}
