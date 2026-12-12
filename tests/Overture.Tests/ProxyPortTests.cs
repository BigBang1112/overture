using System.Net;
using System.Net.Sockets;
using Overture.Contracts;

namespace Overture.Tests;

public sealed class ProxyPortTests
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

    [Test]
    [Arguments(new string[0], true, ProxyPort.Default)]
    [Arguments(new[] { "--port", "9100" }, true, 9100)]
    [Arguments(new[] { "--port", "0" }, true, 0)]
    [Arguments(new[] { "--port", "70000" }, false, 70000)]
    [Arguments(new[] { "--port", "-1" }, false, 0)]
    [Arguments(new[] { "--port" }, false, ProxyPort.Default)]
    public async Task PortOptionIsParsed(string[] arguments, bool valid, int port)
    {
        await Assert.That(ProxyPort.TryParseArguments(arguments, out var parsed)).IsEqualTo(valid);
        await Assert.That(parsed).IsEqualTo(port);
    }

    private static CancellationTokenSource Timeout(CancellationToken cancellationToken)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        return timeout;
    }
}
