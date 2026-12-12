using System.Net.Sockets;
using System.Net;
using Overture.Contracts.Captures;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

[IntegrationTest]
public sealed class ProxyTunnelTests
{
    [Test]
    public async Task PlainHttpAndHttpsConnectShareOneLoopbackPort(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);

        using (var client = proxy.CreateClient())
        {
            var plain = await client.GetStringAsync(origin.Http("/json"), timeout.Token);
            var secure = await client.GetStringAsync(origin.Https("/json"), timeout.Token);
            await Assert.That(plain).Contains("hello");
            await Assert.That(secure).IsEqualTo(plain);
        }

        var http = await proxy.WaitForCaptureAsync(
            capture => capture.Kind == CaptureKind.Http && capture.State == CaptureState.Completed, timeout.Token);
        await Assert.That(http.Url).IsEqualTo(origin.Http("/json").AbsoluteUri);
        await Assert.That(http.StatusCode).IsEqualTo(200);

        // Disposing the client closes the pooled tunnel, which completes its capture.
        var tunnel = await proxy.WaitForCaptureAsync(
            capture => capture.Kind == CaptureKind.Tunnel && capture.State == CaptureState.Completed, timeout.Token);
        await Assert.That(tunnel.Method).IsEqualTo("CONNECT");
        await Assert.That(tunnel.Url).IsEqualTo(origin.HttpsBase.Authority);
        await Assert.That(tunnel.StatusCode).IsEqualTo(200);
        await Assert.That(tunnel.TunnelReason).Contains("without decrypting");
        await Assert.That(tunnel.BytesSent > 0 && tunnel.BytesReceived > 0).IsTrue();
        await Assert.That(tunnel.Timings.ConnectMilliseconds).IsNotNull();
        await Assert.That(tunnel.ResponseBody).IsNull();
    }

    [Test]
    public async Task RequestsSplitAcrossPacketsAreStillRecognized(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        var authority = origin.HttpBase.Authority;

        using (var connect = await RawHttp.ConnectAsync(proxy.Listening.Port, timeout.Token))
        {
            await connect.SendAsync("CONN", timeout.Token);
            await Task.Delay(150, timeout.Token);
            await connect.SendAsync($"ECT {authority} HTTP/1.1\r\nHost: {authority}\r\n\r\n", timeout.Token);
            await Assert.That(await connect.ReadHeadAsync(timeout.Token)).StartsWith("HTTP/1.1 200 ");

            // The tunnel is a raw byte pipe to the origin.
            await connect.SendAsync($"GET /json HTTP/1.1\r\nHost: {authority}\r\nConnection: close\r\n\r\n", timeout.Token);
            await Assert.That(await connect.ReadToEndAsync(timeout.Token)).Contains("hello");
        }

        using (var get = await RawHttp.ConnectAsync(proxy.Listening.Port, timeout.Token))
        {
            await get.SendAsync("GE", timeout.Token);
            await Task.Delay(150, timeout.Token);
            await get.SendAsync($"T {origin.Http("/json")} HTTP/1.1\r\nHost: {authority}\r\nConnection: close\r\n\r\n", timeout.Token);
            var response = await get.ReadToEndAsync(timeout.Token);
            await Assert.That(response).StartsWith("HTTP/1.1 200 ");
            await Assert.That(response).Contains("hello");
        }
    }

    [Test]
    public async Task UnreachableTunnelTargetIsExplained(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        var closedPort = ClosedPort();

        using (var connect = await RawHttp.ConnectAsync(proxy.Listening.Port, timeout.Token))
        {
            await connect.SendAsync($"CONNECT 127.0.0.1:{closedPort} HTTP/1.1\r\nHost: 127.0.0.1:{closedPort}\r\n\r\n", timeout.Token);
            await Assert.That(await connect.ReadHeadAsync(timeout.Token)).StartsWith("HTTP/1.1 502 ");
        }

        var failed = await proxy.WaitForCaptureAsync(capture => capture.State == CaptureState.Failed, timeout.Token);
        await Assert.That(failed.Kind).IsEqualTo(CaptureKind.Tunnel);
        await Assert.That(failed.StatusCode).IsEqualTo(502);
        await Assert.That(failed.Failure).Contains("refused");
    }

    [Test]
    public async Task MalformedConnectIsRejected(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);

        using var connect = await RawHttp.ConnectAsync(proxy.Listening.Port, timeout.Token);
        await connect.SendAsync("CONNECT no-port-here HTTP/1.1\r\n\r\n", timeout.Token);
        await Assert.That(await connect.ReadHeadAsync(timeout.Token)).StartsWith("HTTP/1.1 400 ");

        var failed = await proxy.WaitForCaptureAsync(capture => capture.State == CaptureState.Failed, timeout.Token);
        await Assert.That(failed.Failure).Contains("malformed");
    }

    internal static int ClosedPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    internal static CancellationTokenSource Timeout(CancellationToken cancellationToken)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        return timeout;
    }
}
