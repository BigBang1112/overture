using System.Net;
using System.Text;
using Overture.Contracts.Captures;
using Overture.Contracts.Ipc.Commands;
using Overture.Contracts.Ipc.Events;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

[IntegrationTest]
public sealed class ProxyCaptureTests
{
    [Test]
    public async Task BodiesHeadersAndTimingsAreCaptured(CancellationToken cancellationToken)
    {
        using var timeout = ProxyTunnelTests.Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var client = proxy.CreateClient();
        const string payload = "{\"name\":\"Overture\"}";

        using (var content = new StringContent(payload, Encoding.UTF8, "application/json"))
        using (var response = await client.PostAsync(origin.Http("/echo"), content, timeout.Token))
        {
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(await response.Content.ReadAsStringAsync(timeout.Token)).Contains("Overture");
        }

        var first = await proxy.WaitForCaptureAsync(
            capture => capture.Method == "POST" && capture.State == CaptureState.Completed, timeout.Token);
        await Assert.That(await CapturedBodies.TextAsync(first.RequestBody!)).IsEqualTo(payload);
        await Assert.That(first.RequestBody!.IsComplete).IsTrue();
        await Assert.That(await CapturedBodies.TextAsync(first.ResponseBody!)).Contains("\"received\"");
        await Assert.That(first.RequestHeaders.Any(header => header is { Name: "Content-Type" })).IsTrue();
        await Assert.That(first.ResponseHeaders.Any(header => header.Name == "Content-Type")).IsTrue();
        await Assert.That(first.Timings.ConnectMilliseconds).IsNotNull();
        await Assert.That(first.Timings.TimeToFirstByteMilliseconds).IsNotNull();
        await Assert.That(first.Timings.DownloadMilliseconds).IsNotNull();
        await Assert.That(first.Timings.TotalMilliseconds).IsNotNull();

        // The proxy keeps its upstream connection, so the next request is labeled as reused, not as zero.
        await client.GetStringAsync(origin.Http("/json"), timeout.Token);
        var second = await proxy.WaitForCaptureAsync(
            capture => capture.Method == "GET" && capture.State == CaptureState.Completed, timeout.Token);
        await Assert.That(second.Timings.ConnectionReused).IsTrue();
        await Assert.That(second.Timings.ConnectMilliseconds).IsNull();
    }

    [Test]
    public async Task LargeBodiesAreForwardedAndCapturedWhole(CancellationToken cancellationToken)
    {
        using var timeout = ProxyTunnelTests.Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var client = proxy.CreateClient();

        var body = await client.GetByteArrayAsync(origin.Http("/large"), timeout.Token);
        await Assert.That(body.Length).IsEqualTo(LoopbackOrigin.LargeBodySize);

        var capture = await proxy.WaitForCaptureAsync(item => item.State == CaptureState.Completed, timeout.Token);
        await Assert.That(capture.ResponseBody!.Length).IsEqualTo(LoopbackOrigin.LargeBodySize);
        await Assert.That(capture.ResponseBody.StorageFailed).IsFalse();
        var stored = await CapturedBodies.BytesAsync(capture.ResponseBody);
        await Assert.That(stored.AsSpan().SequenceEqual(body)).IsTrue();
    }

    [Test]
    public async Task UpstreamFailuresAreExplained(CancellationToken cancellationToken)
    {
        using var timeout = ProxyTunnelTests.Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var client = proxy.CreateClient();
        var target = new Uri($"http://127.0.0.1:{ProxyTunnelTests.ClosedPort()}/missing");

        using var response = await client.GetAsync(target, timeout.Token);
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadGateway);
        await Assert.That(await response.Content.ReadAsStringAsync(timeout.Token)).Contains("refused");

        var failed = await proxy.WaitForCaptureAsync(capture => capture.State == CaptureState.Failed, timeout.Token);
        await Assert.That(failed.Url).IsEqualTo(target.AbsoluteUri);
        await Assert.That(failed.StatusCode).IsEqualTo(502);
        await Assert.That(failed.Failure).Contains("refused");
    }

    [Test]
    public async Task DirectRequestsToTheProxyExplainHowToUseIt(CancellationToken cancellationToken)
    {
        using var timeout = ProxyTunnelTests.Timeout(cancellationToken);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);

        using var raw = await RawHttp.ConnectAsync(proxy.Listening.Port, timeout.Token);
        await raw.SendAsync("GET /api HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n", timeout.Token);
        var response = await raw.ReadToEndAsync(timeout.Token);
        await Assert.That(response).StartsWith("HTTP/1.1 400 ");
        await Assert.That(response).Contains("forward proxy");
    }

    [Test]
    public async Task PausingStopsRecordingButNotForwarding(CancellationToken cancellationToken)
    {
        using var timeout = ProxyTunnelTests.Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var client = proxy.CreateClient();

        await proxy.SendAsync(new SetRecording(false), timeout.Token);
        await proxy.NextAsync<RecordingChanged>(changed => !changed.IsRecording, timeout.Token);
        await Assert.That(await client.GetStringAsync(origin.Http("/paused"), timeout.Token)).IsEqualTo("ok");
        await Assert.That(await client.GetStringAsync(origin.Https("/paused"), timeout.Token)).IsEqualTo("ok");

        await proxy.SendAsync(new SetRecording(true), timeout.Token);
        await proxy.NextAsync<RecordingChanged>(changed => changed.IsRecording, timeout.Token);
        await client.GetStringAsync(origin.Http("/resumed"), timeout.Token);
        await proxy.WaitForCaptureAsync(capture => capture.Url.EndsWith("/resumed", StringComparison.Ordinal), timeout.Token);

        var pausedCaptures = proxy.Seen.OfType<CapturedExchange>()
            .Count(capture => capture.Url.Contains("/paused", StringComparison.Ordinal) || capture.Kind == CaptureKind.Tunnel);
        await Assert.That(pausedCaptures).IsEqualTo(0);
    }

    [Test]
    public async Task DiagnosticsAreStructuredAndLeaveOutCapturedData(CancellationToken cancellationToken)
    {
        using var timeout = ProxyTunnelTests.Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        var proxy = await ProxyHarness.StartAsync(timeout.Token);
        await using (proxy)
        {
            using var client = proxy.CreateClient();
            await client.GetStringAsync(origin.Http("/secret-path?token=hunter2"), timeout.Token);
            await proxy.SendAsync(new SetRecording(false), timeout.Token);
            await proxy.NextAsync<RecordingChanged>(changed => !changed.IsRecording, timeout.Token);
        }

        var lines = proxy.Diagnostics.ToArray();
        await Assert.That(lines.Length > 0).IsTrue();
        await Assert.That(lines.Any(line => line.Contains("Recording", StringComparison.Ordinal))).IsTrue();
        foreach (var line in lines)
        {
            await Assert.That(line).DoesNotContain("secret-path");
            await Assert.That(line).DoesNotContain("hunter2");
            await Assert.That(line).DoesNotContain(origin.HttpBase.Authority);
        }
    }

    [Test]
    public async Task StreamedResponsesArriveIncrementallyAndClientAbortsAreRecorded(CancellationToken cancellationToken)
    {
        using var timeout = ProxyTunnelTests.Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var client = proxy.CreateClient();

        using (var response = await client.GetAsync(origin.Http("/stream"), HttpCompletionOption.ResponseHeadersRead, timeout.Token))
        await using (var body = await response.Content.ReadAsStreamAsync(timeout.Token))
        {
            // The origin never finishes this response, so the chunk only arrives if the proxy relays as it reads.
            var expected = Encoding.UTF8.GetByteCount(LoopbackOrigin.StreamedChunk);
            var buffer = new byte[expected];
            await body.ReadExactlyAsync(buffer, timeout.Token);
            await Assert.That(Encoding.UTF8.GetString(buffer)).IsEqualTo(LoopbackOrigin.StreamedChunk);

            var streaming = await proxy.WaitForCaptureAsync(
                capture => capture.Url.EndsWith("/stream", StringComparison.Ordinal) && capture.StatusCode == 200, timeout.Token);
            await Assert.That(streaming.State).IsEqualTo(CaptureState.InProgress);
        }

        // Disposing the response mid-body aborts the request, which the capture records with what arrived.
        var aborted = await proxy.WaitForCaptureAsync(
            capture => capture.Url.EndsWith("/stream", StringComparison.Ordinal) && capture.State == CaptureState.Failed,
            timeout.Token);
        await Assert.That(aborted.Failure).IsEqualTo("The client closed the connection before the response finished.");
        await Assert.That(await CapturedBodies.TextAsync(aborted.ResponseBody!)).IsEqualTo(LoopbackOrigin.StreamedChunk);
        await Assert.That(aborted.ResponseBody!.IsComplete).IsFalse();
    }
}
