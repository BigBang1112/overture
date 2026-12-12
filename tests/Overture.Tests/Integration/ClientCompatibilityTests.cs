using System.Net;
using System.Net.Sockets;
using System.Text;
using Overture.Contracts.Captures;
using Overture.Tests.Support;
using TUnit.Assertions.Enums;

namespace Overture.Tests.Integration;

/// <summary>Request shapes that real clients send, such as games embedding old libcurl builds.</summary>
[IntegrationTest]
public sealed class ClientCompatibilityTests
{
    [Test]
    public async Task RawHeadersAndChunkFramingSurviveInBothDirections(CancellationToken cancellationToken)
    {
        using var timeout = ProxyTunnelTests.Timeout(cancellationToken);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var client = await RawHttp.ConnectAsync(proxy.Listening.Port, timeout.Token);

        var authority = listener.LocalEndpoint.ToString();
        const string target = "/uncanonical%2fpath?value=%7e";
        const string chunks = "03;flag=yes\r\nA\0B\r\n0\r\nx-Trailer:\t yes\r\n\r\n";
        var headers = $"hOsT:\t{authority} \t\nx-Custom:\tPivoňka \r\n" +
            "X-Custom: duplicate\r\nTransfer-Encoding:\tChunked\r\nTrailer: x-Trailer\r\nConnection: close\r\n";

        await client.SendAsync(
            $"POST HTTP://{authority}{target} HTTP/1.1\r\n{headers}Proxy-Authorization: local-only\r\n\r\n{chunks}",
            timeout.Token);

        using var origin = await listener.AcceptTcpClientAsync(timeout.Token);
        await using var stream = origin.GetStream();
        var expected = Encoding.UTF8.GetBytes($"POST {target} HTTP/1.1\r\n{headers}\r\n{chunks}");
        var received = new byte[expected.Length];
        await stream.ReadExactlyAsync(received, timeout.Token);
        await Assert.That(received).IsEquivalentTo(expected, CollectionOrdering.Matching);

        var response = "HTTP/1.1 200 Custom phrase\r\nx-Reply:\tPivoňka \r\n" +
            $"Transfer-Encoding: chunked\r\nTrailer: x-Trailer\r\nConnection: close\r\n\r\n{chunks}";
        await stream.WriteAsync(Encoding.UTF8.GetBytes(response), timeout.Token);
        await Assert.That(await client.ReadToEndAsync(timeout.Token)).IsEqualTo(response);

        var capture = await proxy.WaitForCaptureAsync(item => item.State == CaptureState.Completed, timeout.Token);
        await Assert.That(Encoding.UTF8.GetString(capture.RequestBody!.Preview)).IsEqualTo("A\0B");
        await Assert.That(Encoding.UTF8.GetString(capture.ResponseBody!.Preview)).IsEqualTo("A\0B");
    }

    [Test]
    public async Task ExpectContinueFlowsBeforeTheClientUploads(CancellationToken cancellationToken)
    {
        using var timeout = ProxyTunnelTests.Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var connection = await RawHttp.ConnectAsync(proxy.Listening.Port, timeout.Token);

        await connection.SendAsync(
            $"POST {origin.Http("/echo")} HTTP/1.1\r\nHost: {origin.HttpBase.Authority}\r\n" +
            "Expect: 100-continue\r\nContent-Length: 4\r\nConnection: close\r\n\r\n", timeout.Token);
        await Assert.That(await connection.ReadHeadAsync(timeout.Token)).StartsWith("HTTP/1.1 100 ");

        await connection.SendAsync("test", timeout.Token);
        await Assert.That(await connection.ReadToEndAsync(timeout.Token)).StartsWith("HTTP/1.1 200 ");
        var capture = await proxy.WaitForCaptureAsync(item => item.State == CaptureState.Completed, timeout.Token);
        await Assert.That(Encoding.UTF8.GetString(capture.RequestBody!.Preview)).IsEqualTo("test");
    }

    [Test]
    public async Task SeparateClientsDoNotShareAnUpstreamConnection(CancellationToken cancellationToken)
    {
        using var timeout = ProxyTunnelTests.Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var first = proxy.CreateClient();
        using var second = proxy.CreateClient();

        await first.GetStringAsync(origin.Http("/json?client=first"), timeout.Token);
        await proxy.WaitForCaptureAsync(item => item.State == CaptureState.Completed, timeout.Token);
        await second.GetStringAsync(origin.Http("/json?client=second"), timeout.Token);
        var capture = await proxy.WaitForCaptureAsync(item => item.State == CaptureState.Completed, timeout.Token);

        await Assert.That(capture.Timings.ConnectionReused).IsFalse();
        await Assert.That(capture.Timings.ConnectMilliseconds).IsNotNull();
    }

    [Test]
    public async Task PipelinedCurlStyleRequestsAreAllForwarded(CancellationToken cancellationToken)
    {
        using var timeout = ProxyTunnelTests.Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        var authority = origin.HttpBase.Authority;

        // libcurl 7.x with pipelining sends the next request before the first response, with an explicit port.
        var request =
            $"GET http://{authority}/json HTTP/1.1\r\nHost: {authority}\r\nAccept: */*\r\n" +
            "Proxy-Connection: Keep-Alive\r\nPragma: no-cache\r\nCache-Control: no-cache, no-store, must-revalidate\r\n\r\n";
        using (var connection = await RawHttp.ConnectAsync(proxy.Listening.Port, timeout.Token))
        {
            await connection.SendAsync(request + request.Replace("/json", "/sample-free", StringComparison.Ordinal) + request.Replace("Accept", "Connection: close\r\nAccept", StringComparison.Ordinal), timeout.Token);
            var responses = await connection.ReadToEndAsync(timeout.Token);
            await Assert.That(responses.Split("HTTP/1.1 200 ").Length - 1).IsEqualTo(3);
        }

        await proxy.WaitForCaptureAsync(capture => capture.Url.EndsWith("/sample-free", StringComparison.Ordinal) && capture.State == CaptureState.Completed, timeout.Token);
    }

    [Test]
    public async Task HostHeaderThatDiffersFromTheTargetIsForwardedToTheTarget(CancellationToken cancellationToken)
    {
        using var timeout = ProxyTunnelTests.Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);

        using (var connection = await RawHttp.ConnectAsync(proxy.Listening.Port, timeout.Token))
        {
            await connection.SendAsync(
                $"GET {origin.Http("/json")} HTTP/1.1\r\nHost: other.example\r\nConnection: close\r\n\r\n", timeout.Token);
            var response = await connection.ReadToEndAsync(timeout.Token);
            await Assert.That(response).StartsWith("HTTP/1.1 200 ");
            await Assert.That(response).Contains("hello");
        }

        var capture = await proxy.WaitForCaptureAsync(item => item.State == CaptureState.Completed, timeout.Token);
        await Assert.That(capture.Url).IsEqualTo(origin.Http("/json").AbsoluteUri);
    }

    [Test]
    public async Task RequestsTheParserRejectsAreCapturedWithTheReason(CancellationToken cancellationToken)
    {
        using var timeout = ProxyTunnelTests.Timeout(cancellationToken);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);

        using (var connection = await RawHttp.ConnectAsync(proxy.Listening.Port, timeout.Token))
        {
            // A header line without a colon is malformed.
            await connection.SendAsync("GET http://example.test/ HTTP/1.1\r\nBad Header\r\n\r\n", timeout.Token);
            await Assert.That(await connection.ReadHeadAsync(timeout.Token)).StartsWith("HTTP/1.1 400 ");
        }

        var capture = await proxy.WaitForCaptureAsync(item => item.State == CaptureState.Failed, timeout.Token);
        await Assert.That(capture.Method).IsEqualTo("—");
        await Assert.That(capture.Url).IsEqualTo("(request rejected before forwarding)");
        await Assert.That(capture.StatusCode).IsEqualTo(400);
        await Assert.That(capture.Failure).StartsWith("Overture could not read this request, so it answered 400");
        await Assert.That(capture.Failure).Contains("Bad Header");

        // The reason quotes the request, so it stays out of diagnostics.
        await Assert.That(proxy.Diagnostics.Any(line => line.Contains("Bad Header", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task UppercaseSchemesRouteWithoutChangingBodyBytes(CancellationToken cancellationToken)
    {
        using var timeout = ProxyTunnelTests.Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        var authority = origin.HttpBase.Authority;

        // libcurl 7.54 writes "HTTP://" when a proxy is used and the port is set separately.
        const string body = "GET HTTP://inside.body/ HTTP/1.1";
        var requests =
            $"GET HTTP://{authority}/json HTTP/1.1\r\nHost: {authority}\r\n\r\n" +
            $"POST HTTP://{authority}/echo HTTP/1.1\r\nHost: {authority}\r\nContent-Length: {body.Length}\r\n\r\n{body}" +
            $"POST HTTP://{authority}/echo?chunked HTTP/1.1\r\nHost: {authority}\r\nTransfer-Encoding: chunked\r\n" +
            $"Connection: close\r\n\r\n{body.Length:x}\r\n{body}\r\n0\r\n\r\n";
        using (var connection = await RawHttp.ConnectAsync(proxy.Listening.Port, timeout.Token))
        {
            await connection.SendAsync(requests, timeout.Token);
            var responses = await connection.ReadToEndAsync(timeout.Token);
            await Assert.That(responses.Split("HTTP/1.1 200 ").Length - 1).IsEqualTo(3);
            await Assert.That(responses.Split(body).Length - 1).IsEqualTo(2);
        }

        var capture = await proxy.WaitForCaptureAsync(
            item => item.Url.EndsWith("/echo?chunked", StringComparison.Ordinal) && item.State == CaptureState.Completed,
            timeout.Token);
        await Assert.That(capture.Url).IsEqualTo(origin.Http("/echo?chunked").AbsoluteUri);
        await Assert.That(capture.Note).IsNull();
    }

    [Test]
    public async Task NonAsciiHeaderValuesAreForwardedUnchangedInBothDirections(CancellationToken cancellationToken)
    {
        using var timeout = ProxyTunnelTests.Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);

        // Some clients put UTF-8 text, such as a player or machine name, into headers.
        const string value = "Pivoňka žluťoučký";
        using (var connection = await RawHttp.ConnectAsync(proxy.Listening.Port, timeout.Token))
        {
            await connection.SendAsync(
                $"GET {origin.Http("/header")} HTTP/1.1\r\nHost: {origin.HttpBase.Authority}\r\n" +
                $"{LoopbackOrigin.EchoedHeader}: {value}\r\nConnection: close\r\n\r\n",
                timeout.Token);
            var response = await connection.ReadToEndAsync(timeout.Token);
            await Assert.That(response).StartsWith("HTTP/1.1 200 ");
            await Assert.That(response).Contains($"{LoopbackOrigin.EchoedResponseHeader}: {value}\r\n");
            await Assert.That(response.Split("\r\n\r\n", 2)[1]).Contains(value);
        }

        var capture = await proxy.WaitForCaptureAsync(item => item.State == CaptureState.Completed, timeout.Token);
        await Assert.That(capture.RequestHeaders).Contains(new CapturedHeader(LoopbackOrigin.EchoedHeader, value));
        await Assert.That(capture.ResponseHeaders).Contains(new CapturedHeader(LoopbackOrigin.EchoedResponseHeader, value));
    }
}
