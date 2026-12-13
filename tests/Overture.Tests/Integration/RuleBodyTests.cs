using System.Globalization;
using System.Net;
using System.Security.Cryptography;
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

    private const string LargeBodyScript = """
        void OnRequest(Request request)
        {
            if (request.Url.AbsolutePath == "/digest")
            {
                Array.Reverse(request.Body!);
            }
        }

        void OnResponse(Response response)
        {
            response.Headers["X-Rule"] = $"body offered: {response.HasBody}";
            if (!response.HasBody)
            {
                return;
            }

            switch (response.Url.Query)
            {
                case "?grow":
                    response.Body = response.Body!.Concat(response.Body!).ToArray();
                    break;
                case "?small":
                    response.BodyText = "small";
                    break;
                case "?throw":
                    response.Body = new byte[response.Body!.Length + 1];
                    throw new InvalidOperationException("failed after replacing the body");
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
        await Assert.That(await CapturedBodies.TextAsync(echo.RequestBody!)).IsEqualTo("{\"name\":\"a rule\"}");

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
        await Assert.That(await CapturedBodies.TextAsync(rewritten.ResponseBody!)).EndsWith("rewritten by a rule");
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

    [Test]
    public async Task RulesReadAndReplaceBodiesTooLargeToSendInline(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var client = proxy.CreateClient();
        var loaded = await proxy.ConfigureRulesAsync(LargeBodyScript, timeout.Token);
        await Assert.That(loaded.Error).IsNull();

        // A 3 MB response doubled to 6 MB, both ways through the body file.
        var grow = origin.Http("/huge?grow");
        var grown = await client.GetByteArrayAsync(grow, timeout.Token);
        await Assert.That(grown.Length).IsEqualTo(2 * LoopbackOrigin.HugeBodySize);
        await Assert.That(grown.All(value => value == LoopbackOrigin.HugeBodyByte)).IsTrue();
        var grownCapture = await proxy.WaitForCaptureAsync(
            item => item.Url == grow.AbsoluteUri && item.State == CaptureState.Completed, timeout.Token);
        await Assert.That(grownCapture.ResponseRule!.Outcome).IsEqualTo(RuleOutcome.Applied);
        await Assert.That(grownCapture.ResponseRule.BodyOffered).IsTrue();
        await Assert.That(grownCapture.ResponseRule.BodyLimit).IsEqualTo(RuleLimits.DefaultBodyLimit);
        await Assert.That(grownCapture.ResponseRule.ReplacedBodyLength).IsEqualTo(2 * LoopbackOrigin.HugeBodySize);
        await Assert.That(grownCapture.ResponseBody!.Length).IsEqualTo(2 * LoopbackOrigin.HugeBodySize);

        // A 3 MB response replaced with a short one, which comes back inline.
        var shrink = origin.Http("/huge?small");
        await Assert.That(await client.GetStringAsync(shrink, timeout.Token)).IsEqualTo("small");

        // A 2 MB request reversed in place, so the replacement has the original's length.
        var upload = new byte[2 * RuleLimits.BytesPerMiB];
        new Random(7).NextBytes(upload);
        using (var content = new ByteArrayContent(upload))
        using (var response = await client.PostAsync(origin.Http("/digest"), content, timeout.Token))
        {
            var reversed = upload.Reverse().ToArray();
            await Assert.That(await response.Content.ReadAsStringAsync(timeout.Token))
                .IsEqualTo($"{reversed.Length} {Convert.ToHexString(SHA256.HashData(reversed))}");
        }

        var posted = await proxy.WaitForCaptureAsync(
            item => item.Method == "POST" && item.State == CaptureState.Completed, timeout.Token);
        await Assert.That(posted.RequestRule!.ReplacedBodyLength).IsEqualTo(upload.Length);

        // Each body's file goes once its exchange ends, which is just after the capture completes.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (RuleBodyFiles(proxy).Length > 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50, timeout.Token);
        }

        await Assert.That(RuleBodyFiles(proxy)).IsEmpty();
    }

    [Test]
    public async Task RuleThatFailsOnALargeBodyForwardsTheOriginal(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var client = proxy.CreateClient();
        await proxy.ConfigureRulesAsync(LargeBodyScript, timeout.Token);

        var target = origin.Http("/huge?throw");
        var body = await client.GetByteArrayAsync(target, timeout.Token);
        await Assert.That(body.Length).IsEqualTo(LoopbackOrigin.HugeBodySize);
        await Assert.That(body.All(value => value == LoopbackOrigin.HugeBodyByte)).IsTrue();

        var capture = await proxy.WaitForCaptureAsync(
            item => item.Url == target.AbsoluteUri && item.State == CaptureState.Completed, timeout.Token);
        await Assert.That(capture.ResponseRule!.Outcome).IsEqualTo(RuleOutcome.Failed);
        await Assert.That(capture.ResponseRule.Error).Contains("after replacing").And.Contains("original response");
        await Assert.That(capture.ResponseRule.ReplacedBodyLength).IsNull();
        await Assert.That(capture.ResponseHeaders).Contains(
            new CapturedHeader("Content-Length", LoopbackOrigin.HugeBodySize.ToString(CultureInfo.InvariantCulture)));
    }

    [Test]
    public async Task BodiesOverTheChosenLimitPassThroughUnoffered(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var client = proxy.CreateClient();
        await proxy.ConfigureRulesAsync(LargeBodyScript, bodyLimitMiB: 1, timeout.Token);

        var target = origin.Http("/huge?small");
        var body = await client.GetByteArrayAsync(target, timeout.Token);
        await Assert.That(body.Length).IsEqualTo(LoopbackOrigin.HugeBodySize);

        var capture = await proxy.WaitForCaptureAsync(
            item => item.Url == target.AbsoluteUri && item.State == CaptureState.Completed, timeout.Token);
        await Assert.That(capture.ResponseRule!.BodyOffered).IsFalse();
        await Assert.That(capture.ResponseRule.BodyLimit).IsEqualTo(RuleLimits.BytesPerMiB);
        await Assert.That(capture.ResponseRule.Outcome).IsEqualTo(RuleOutcome.Applied);
        await Assert.That(capture.ResponseHeaders).Contains(new CapturedHeader("X-Rule", "body offered: False"));
    }

    /// <summary>The files of bodies offered to rules, and of replacements, that are still there.</summary>
    private static string[] RuleBodyFiles(ProxyHarness proxy)
    {
        var captures = Path.Combine(proxy.DataDirectory, "captures");
        return Directory.Exists(captures)
            ? Directory.GetDirectories(captures, "rules", SearchOption.AllDirectories)
                .SelectMany(folder => Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
                .ToArray()
            : [];
    }

    private static CancellationTokenSource Timeout(CancellationToken cancellationToken)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        return timeout;
    }
}
