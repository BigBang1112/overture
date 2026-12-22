using System.Net.Security;
using Overture.Contracts.Captures;
using Overture.Proxy.Http;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

/// <summary>Exchanges that one side leaves before they finish.</summary>
[IntegrationTest]
public sealed class DisconnectTests
{
    [Test]
    public async Task TlsClientsThatStopWaitingAreReportedAsTimedOut(CancellationToken cancellationToken)
    {
        using var timeout = ProxyTunnelTests.Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var overtureRoot = await proxy.EnableInspectionAsync(timeout.Token);
        var authority = origin.Https("/").Authority;

        using var raw = await RawHttp.ConnectAsync(proxy.Listening.Port, timeout.Token);
        await raw.SendAsync($"CONNECT {authority} HTTP/1.1\r\nHost: {authority}\r\n\r\n", timeout.Token);
        await Assert.That(await raw.ReadHeadAsync(timeout.Token)).StartsWith("HTTP/1.1 200 ");
        await using var tls = new SslStream(raw.Stream, leaveInnerStreamOpen: true);
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "127.0.0.1",
            RemoteCertificateValidationCallback = proxy.CreateValidator(overtureRoot)
        }, timeout.Token);
        await tls.WriteAsync(System.Text.Encoding.ASCII.GetBytes($"GET /never HTTP/1.1\r\nHost: {authority}\r\n\r\n"), timeout.Token);
        await Task.Delay(TimeSpan.FromSeconds(6), timeout.Token);

        // The TLS goodbye stays unread in front of the FIN, which must not hide that the client left.
        await tls.ShutdownAsync();
        raw.CloseSending();

        var capture = await FinishedAsync(proxy, "/never", timeout.Token);
        await Assert.That(capture.State).IsEqualTo(CaptureState.Failed);
        await Assert.That(capture.FailureKind).IsEqualTo(FailureKind.ClientClosed);
        await Assert.That(capture.StatusCode).IsNull();
        await Assert.That(capture.Failure).StartsWith("The client closed the connection after about ");
        await Assert.That(capture.Failure).EndsWith("before the server responded. It probably timed out.");
    }

    [Test]
    public async Task ResponsesAfterTheClientLeftBlameTheClient(CancellationToken cancellationToken)
    {
        using var timeout = ProxyTunnelTests.Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);

        using var raw = await RequestAsync(proxy, origin.Http("/late"), timeout.Token);
        await proxy.WaitForCaptureAsync(item => item.Url.EndsWith("/late", StringComparison.Ordinal), timeout.Token);
        raw.Reset();

        var capture = await FinishedAsync(proxy, "/late", timeout.Token);
        await Assert.That(capture.FailureKind).IsEqualTo(FailureKind.ClientClosed);
        await Assert.That(capture.Failure).IsEqualTo("The client closed the connection before the server responded.");
        await Assert.That(capture.ResponseBody?.IsInterrupted).IsNotEqualTo(false);
    }

    [Test]
    public async Task HalfClosedClientsStillGetLateResponses(CancellationToken cancellationToken)
    {
        using var timeout = ProxyTunnelTests.Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);

        using var raw = await RequestAsync(proxy, origin.Http("/late"), timeout.Token);
        raw.CloseSending();
        await Assert.That(await raw.ReadToEndAsync(timeout.Token)).StartsWith("HTTP/1.1 200 ");

        var capture = await FinishedAsync(proxy, "/late", timeout.Token);
        await Assert.That(capture.State).IsEqualTo(CaptureState.Completed);
        await Assert.That(capture.Note).IsEqualTo(HttpForwarder.LateNote);
    }

    [Test]
    public async Task ServersThatCloseWithoutRespondingAreNamed(CancellationToken cancellationToken)
    {
        using var timeout = ProxyTunnelTests.Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);

        using var raw = await RequestAsync(proxy, origin.Http("/drop"), timeout.Token);
        await Assert.That(await raw.ReadToEndAsync(timeout.Token)).StartsWith("HTTP/1.1 502 ");

        var capture = await FinishedAsync(proxy, "/drop", timeout.Token);
        await Assert.That(capture.FailureKind).IsEqualTo(FailureKind.ServerClosed);
        await Assert.That(capture.Failure).StartsWith("The server ");
    }

    [Test]
    public async Task ExchangesCutOffByTheProxyStoppingKeepWhatArrived(CancellationToken cancellationToken)
    {
        using var timeout = ProxyTunnelTests.Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var streaming = await RequestAsync(proxy, origin.Http("/stream"), timeout.Token);
        using var waiting = await RequestAsync(proxy, origin.Http("/never"), timeout.Token);
        await proxy.WaitForCaptureAsync(item => item.Url.EndsWith("/never", StringComparison.Ordinal), timeout.Token);
        while (Directory.GetFiles(proxy.CaptureFolder, "*-response.body").Length == 0)
        {
            await Task.Delay(20, timeout.Token);
        }

        await proxy.StopAsync();

        var stream = proxy.Seen.OfType<CapturedExchange>().Last(item => item.Url.EndsWith("/stream", StringComparison.Ordinal));
        await Assert.That(stream.State).IsEqualTo(CaptureState.Failed);
        await Assert.That(stream.Failure).IsEqualTo(CapturedExchange.ProxyStoppedFailure);
        await Assert.That(stream.FailureKind).IsNull();
        await Assert.That(stream.ResponseBody!.IsInterrupted).IsTrue();
        await Assert.That(await CapturedBodies.TextAsync(stream.ResponseBody)).IsEqualTo(LoopbackOrigin.StreamedChunk);
        var never = proxy.Seen.OfType<CapturedExchange>().Last(item => item.Url.EndsWith("/never", StringComparison.Ordinal));
        await Assert.That(never.Failure).IsEqualTo(CapturedExchange.ProxyStoppedFailure);
    }

    [Test]
    public async Task InspectedTunnelsOpenWhenTheProxyStopsAreCompleted(CancellationToken cancellationToken)
    {
        using var timeout = ProxyTunnelTests.Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var overtureRoot = await proxy.EnableInspectionAsync(timeout.Token);
        using var client = proxy.CreateClient(overtureRoot);
        using var response = await client.GetAsync(origin.Https("/stream"), HttpCompletionOption.ResponseHeadersRead, timeout.Token);

        await proxy.StopAsync();

        var captures = proxy.Seen.OfType<CapturedExchange>().ToArray();
        var tunnel = captures.Last(item => item.Kind == CaptureKind.Tunnel);
        await Assert.That(tunnel.State).IsEqualTo(CaptureState.Completed);
        await Assert.That(tunnel.Failure).IsNull();
        var stream = captures.Last(item => item.Kind == CaptureKind.Http);
        await Assert.That(stream.Failure).IsEqualTo(CapturedExchange.ProxyStoppedFailure);
    }

    private static async Task<RawHttp> RequestAsync(ProxyHarness proxy, Uri target, CancellationToken cancellationToken)
    {
        var raw = await RawHttp.ConnectAsync(proxy.Listening.Port, cancellationToken);
        await raw.SendAsync($"GET {target.AbsoluteUri} HTTP/1.1\r\nHost: {target.Authority}\r\n\r\n", cancellationToken);
        return raw;
    }

    private static Task<CapturedExchange> FinishedAsync(ProxyHarness proxy, string path, CancellationToken cancellationToken)
    {
        return proxy.WaitForCaptureAsync(
            item => item.Url.EndsWith(path, StringComparison.Ordinal) && item.State != CaptureState.InProgress, cancellationToken);
    }
}
