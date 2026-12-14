using System.Globalization;
using System.Text;
using Overture.Contracts.Captures;
using Overture.Contracts.Ipc.Commands;
using Overture.Contracts.Ipc.Events;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

[IntegrationTest]
public sealed class RequestResendTests
{
    [Test]
    public async Task ResentRequestsAreForwardedAndCapturedWhileRecordingIsPaused(CancellationToken cancellationToken)
    {
        using var timeout = ProxyTunnelTests.Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        await proxy.SendAsync(new SetRecording(false), timeout.Token);
        await proxy.NextAsync<RecordingChanged>(changed => !changed.IsRecording, timeout.Token);
        const string payload = "{\"name\":\"edited\"}";
        var bodyFile = await WriteBodyAsync(proxy, payload, timeout.Token);

        await proxy.SendAsync(new ResendRequest(7, "PUT", origin.Http("/echo").AbsoluteUri,
        [
            new CapturedHeader("Content-Type", "application/json"),
            new CapturedHeader("X-Name", "edited"),
            // Overture sets these itself.
            new CapturedHeader("Host", "ignored.example"),
            new CapturedHeader("Content-Length", "999")
        ], bodyFile), timeout.Token);

        var capture = await proxy.WaitForCaptureAsync(
            item => item.ResendId == 7 && item.State != CaptureState.InProgress, timeout.Token);
        await Assert.That(capture.State).IsEqualTo(CaptureState.Completed);
        await Assert.That(capture.StatusCode).IsEqualTo(200);
        await Assert.That(capture.Method).IsEqualTo("PUT");
        await Assert.That(capture.ClientProcess?.Name).IsEqualTo("Overture");
        await Assert.That(Header(capture, "Host")).IsEqualTo(origin.HttpBase.Authority);
        await Assert.That(Header(capture, "Content-Length")).IsEqualTo(payload.Length.ToString(CultureInfo.InvariantCulture));
        await Assert.That(Header(capture, "X-Name")).IsEqualTo("edited");
        await Assert.That(await CapturedBodies.TextAsync(capture.RequestBody!)).IsEqualTo(payload);
        var echoed = await CapturedBodies.TextAsync(capture.ResponseBody!);
        await Assert.That(echoed).Contains("\"method\":\"PUT\"");
        await Assert.That(echoed).Contains("edited");
        // The proxy deletes the body once the connection it sent it on closes, just after the capture completes.
        while (File.Exists(bodyFile))
        {
            await Task.Delay(20, timeout.Token);
        }
    }

    [Test]
    public async Task ResentHttpsRequestsGoStraightToTheServerWithoutInspection(CancellationToken cancellationToken)
    {
        using var timeout = ProxyTunnelTests.Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);

        await proxy.SendAsync(new ResendRequest(1, "GET", origin.Https("/header").AbsoluteUri,
            [new CapturedHeader(LoopbackOrigin.EchoedHeader, "secure")], BodyFile: null), timeout.Token);

        var capture = await proxy.WaitForCaptureAsync(
            item => item.ResendId == 1 && item.State != CaptureState.InProgress, timeout.Token);
        await Assert.That(capture.State).IsEqualTo(CaptureState.Completed);
        await Assert.That(capture.StatusCode).IsEqualTo(200);
        await Assert.That(capture.Url).IsEqualTo(origin.Https("/header").AbsoluteUri);
        await Assert.That(capture.UpstreamTls).IsNotNull();
        await Assert.That(capture.ClientTls).IsNull();
        await Assert.That(capture.IsInspected).IsFalse();
        await Assert.That(capture.ResponseHeaders.Any(header =>
            header is { Name: LoopbackOrigin.EchoedResponseHeader, Value: "secure" })).IsTrue();
        await Assert.That(capture.RequestHeaders.Any(header => header.Name == "Content-Length")).IsFalse();
    }

    [Test]
    public async Task ResendsThatCannotBeSentAreCapturedAsFailures(CancellationToken cancellationToken)
    {
        using var timeout = ProxyTunnelTests.Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        var outside = Path.Combine(proxy.DataDirectory, "outside.body");
        await File.WriteAllTextAsync(outside, "not the proxy's to delete", timeout.Token);

        await proxy.SendAsync(new ResendRequest(1, "CONNECT", origin.Http("/").AbsoluteUri, [], null), timeout.Token);
        await proxy.SendAsync(new ResendRequest(2, "POST", origin.Http("/echo").AbsoluteUri, [], outside), timeout.Token);

        // The proxy sends both at once, so either can be captured first.
        var connect = await CapturedAsync(proxy, 1, timeout.Token);
        await Assert.That(connect.State).IsEqualTo(CaptureState.Failed);
        await Assert.That(connect.Failure).Contains("CONNECT");
        var outsideBody = await CapturedAsync(proxy, 2, timeout.Token);
        await Assert.That(outsideBody.State).IsEqualTo(CaptureState.Failed);
        await Assert.That(outsideBody.Failure).Contains("could not read the body");
        await Assert.That(File.Exists(outside)).IsTrue();
    }

    /// <summary>The capture of a resend, among the events already read or the next ones.</summary>
    private static async Task<CapturedExchange> CapturedAsync(ProxyHarness proxy, long resendId, CancellationToken cancellationToken)
    {
        return proxy.Seen.OfType<CapturedExchange>().FirstOrDefault(item => item.ResendId == resendId)
            ?? await proxy.WaitForCaptureAsync(item => item.ResendId == resendId, cancellationToken);
    }

    private static async Task<string> WriteBodyAsync(ProxyHarness proxy, string text, CancellationToken cancellationToken)
    {
        var folder = Path.Combine(proxy.CaptureFolder, ResendRequest.BodyFolder);
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, $"{Guid.NewGuid():N}.body");
        await File.WriteAllTextAsync(file, text, new UTF8Encoding(false), cancellationToken);
        return file;
    }

    private static string? Header(CapturedExchange capture, string name)
    {
        return capture.RequestHeaders.SingleOrDefault(
            header => string.Equals(header.Name, name, StringComparison.OrdinalIgnoreCase))?.Value;
    }
}
