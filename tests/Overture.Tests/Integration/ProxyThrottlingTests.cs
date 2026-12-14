using System.Diagnostics;
using Overture.Contracts.Captures;
using Overture.Contracts.Ipc.Commands;
using Overture.Contracts.Throttling;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

[IntegrationTest]
public sealed class ProxyThrottlingTests
{
    private const int LatencyMilliseconds = 700;

    // 800 kbit/s is 100,000 bytes a second.
    private const int Kbps = 800;
    private const double BytesPerSecond = Kbps * 125.0;

    [Test]
    public async Task LatencyIsAddedToEachRequestExceptForHostsWithTheirOwnLimits(CancellationToken cancellationToken)
    {
        using var timeout = ProxyTunnelTests.Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var client = proxy.CreateClient();
        var limits = new NetworkLimits(LatencyMilliseconds, 0, 0);
        await ConfigureAsync(proxy, limits, [new HostLimits("localhost", NetworkLimits.None)], timeout.Token);

        var watch = Stopwatch.StartNew();
        await client.GetStringAsync(origin.Http("/json"), timeout.Token);
        await Assert.That(watch.ElapsedMilliseconds).IsGreaterThanOrEqualTo(LatencyMilliseconds - 50);
        var slow = await proxy.WaitForCaptureAsync(item => item.State == CaptureState.Completed, timeout.Token);
        await Assert.That(slow.Throttle).IsEqualTo(new CapturedThrottle(null, limits));
        await Assert.That(slow.Timings.TimeToFirstByteMilliseconds ?? 0).IsGreaterThanOrEqualTo(LatencyMilliseconds - 50);

        var local = new UriBuilder(origin.Http("/json")) { Host = "localhost" }.Uri;
        await client.GetStringAsync(local, timeout.Token);
        var fast = await proxy.WaitForCaptureAsync(
            item => item.State == CaptureState.Completed && item.Url.StartsWith("http://localhost", StringComparison.Ordinal),
            timeout.Token);
        await Assert.That(fast.Throttle).IsNull();

        // Turning throttling off applies to the next request.
        await ConfigureAsync(proxy, NetworkLimits.None, [], timeout.Token);
        await client.GetStringAsync(origin.Http("/sample-free"), timeout.Token);
        var after = await proxy.WaitForCaptureAsync(item => item.State == CaptureState.Completed, timeout.Token);
        await Assert.That(after.Throttle).IsNull();
    }

    [Test]
    public async Task DownloadsAndUploadsGoNoFasterThanTheLimit(CancellationToken cancellationToken)
    {
        using var timeout = ProxyTunnelTests.Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var client = proxy.CreateClient();

        await ConfigureAsync(proxy, new NetworkLimits(0, Kbps, 0), [], timeout.Token);
        var watch = Stopwatch.StartNew();
        var body = await client.GetByteArrayAsync(origin.Http("/large"), timeout.Token);
        await Assert.That(body.Length).IsEqualTo(LoopbackOrigin.LargeBodySize);
        await Assert.That(watch.Elapsed.TotalSeconds).IsGreaterThanOrEqualTo(Seconds(LoopbackOrigin.LargeBodySize));

        // Connections share the link: two downloads at once take as long as one twice the size.
        watch.Restart();
        await Task.WhenAll(
            client.GetByteArrayAsync(origin.Http("/large?first"), timeout.Token),
            client.GetByteArrayAsync(origin.Http("/large?second"), timeout.Token));
        await Assert.That(watch.Elapsed.TotalSeconds).IsGreaterThanOrEqualTo(Seconds(2 * LoopbackOrigin.LargeBodySize));

        await ConfigureAsync(proxy, new NetworkLimits(0, 0, Kbps), [], timeout.Token);
        const int uploadSize = 100_000;
        using var content = new ByteArrayContent(new byte[uploadSize]);
        watch.Restart();
        using var response = await client.PostAsync(origin.Http("/echo"), content, timeout.Token);
        response.EnsureSuccessStatusCode();
        await Assert.That(watch.Elapsed.TotalSeconds).IsGreaterThanOrEqualTo(Seconds(uploadSize));
    }

    [Test]
    public async Task TunnelsAreSlowedDownToo(CancellationToken cancellationToken)
    {
        using var timeout = ProxyTunnelTests.Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var client = proxy.CreateClient();
        var limits = new NetworkLimits(LatencyMilliseconds, Kbps, 0);
        await ConfigureAsync(proxy, limits, [], timeout.Token);

        // Without inspection the tunnel is relayed as bytes, which the download limit paces all the same.
        var watch = Stopwatch.StartNew();
        var body = await client.GetByteArrayAsync(origin.Https("/large"), timeout.Token);
        await Assert.That(body.Length).IsEqualTo(LoopbackOrigin.LargeBodySize);
        await Assert.That(watch.Elapsed.TotalSeconds)
            .IsGreaterThanOrEqualTo(LatencyMilliseconds / 1000.0 + Seconds(LoopbackOrigin.LargeBodySize));

        client.Dispose();
        var tunnel = await proxy.WaitForCaptureAsync(
            item => item.Kind == CaptureKind.Tunnel && item.State != CaptureState.InProgress, timeout.Token);
        await Assert.That(tunnel.Throttle).IsEqualTo(new CapturedThrottle(null, limits));
    }

    /// <summary>The fewest seconds the limit allows for the bytes, less a little for timer rounding.</summary>
    private static double Seconds(int bytes)
    {
        return bytes / BytesPerSecond * 0.95;
    }

    private static async Task ConfigureAsync(
        ProxyHarness proxy, NetworkLimits allHosts, IReadOnlyList<HostLimits> hosts, CancellationToken cancellationToken)
    {
        var applied = proxy.Diagnostics.Count(line => line.Contains("Throttling set to", StringComparison.Ordinal));
        await proxy.SendAsync(new ConfigureThrottling(allHosts, hosts), cancellationToken);
        while (proxy.Diagnostics.Count(line => line.Contains("Throttling set to", StringComparison.Ordinal)) == applied)
        {
            await Task.Delay(20, cancellationToken);
        }
    }
}
