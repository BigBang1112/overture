using System.Net.Sockets;
using System.Net;
using Overture.Contracts.Ipc.Events;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

[IntegrationTest]
public sealed class ProxyListenTests
{
    [Test]
    public async Task ProxyListensOnTheRequestedPort(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        var port = DesktopTests.FreePort();
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token, port);

        await Assert.That(proxy.Listening.Port).IsEqualTo(port);
        using var client = proxy.CreateClient();
        await Assert.That(await client.GetStringAsync(origin.Http("/json"), timeout.Token)).Contains("hello");
    }

    [Test]
    public async Task PortInUseIsReportedInsteadOfPickingAnother(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        using var occupant = new TcpListener(IPAddress.Loopback, 0);
        occupant.Start();
        var port = ((IPEndPoint)occupant.LocalEndpoint).Port;

        await using var proxy = ProxyHarness.Launch(port);
        var failed = await proxy.NextAsync<ListenFailed>(_ => true, timeout.Token);
        await Assert.That(failed.Port).IsEqualTo(port);
        await Assert.That(failed.Reason).IsEqualTo(
            $"Port {port} is already in use by another program. Close it, or choose another port for Overture.");
        await Assert.That(proxy.Seen.OfType<ProxyListening>().Any()).IsFalse();
    }

    private static CancellationTokenSource Timeout(CancellationToken cancellationToken)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        return timeout;
    }
}
