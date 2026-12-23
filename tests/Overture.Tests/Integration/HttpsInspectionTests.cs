using System.Net.WebSockets;
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Overture.Contracts.Captures;
using Overture.Contracts.Ipc.Commands;
using Overture.Contracts.Ipc.Events;
using Overture.Proxy.Http;
using Overture.Proxy.Tunnels;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

[IntegrationTest]
public sealed class HttpsInspectionTests
{
    [Test]
    public async Task InspectedHttpsIsCapturedAsSeparateRequests(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var overtureRoot = await proxy.EnableInspectionAsync(timeout.Token);

        using (var client = proxy.CreateClient(overtureRoot))
        {
            await Assert.That(await client.GetStringAsync(origin.Https("/json"), timeout.Token)).Contains("hello");
            await Assert.That(await client.GetStringAsync(origin.Https("/json?again=1"), timeout.Token)).Contains("hello");
            using var content = new StringContent("secret body", Encoding.UTF8);
            using var posted = await client.PostAsync(origin.Https("/echo"), content, timeout.Token);
            await Assert.That(await posted.Content.ReadAsStringAsync(timeout.Token)).Contains("secret body");
        }

        // The client was shown a certificate from Overture's authority, not the origin's.
        await Assert.That(proxy.PresentedIssuers.Distinct()).IsEquivalentTo(new[] { overtureRoot.Subject });

        var first = await proxy.WaitForCaptureAsync(
            capture => capture.Url == origin.Https("/json").AbsoluteUri && capture.State == CaptureState.Completed,
            timeout.Token);
        await Assert.That(first.Kind).IsEqualTo(CaptureKind.Http);
        await Assert.That(first.IsInspected).IsTrue();
        await Assert.That(first.StatusCode).IsEqualTo(200);
        await Assert.That(await CapturedBodies.TextAsync(first.ResponseBody!)).Contains("hello");
        await Assert.That(first.ClientTls!.Protocol).StartsWith("Tls");
        await Assert.That(first.UpstreamTls!.Protocol).StartsWith("Tls");
        await Assert.That(first.UpstreamTls!.CipherSuite).StartsWith("TLS_");
        await Assert.That(first.Timings.ConnectMilliseconds).IsNotNull();
        await Assert.That(first.Timings.TlsHandshakeMilliseconds).IsNotNull();

        var second = await proxy.WaitForCaptureAsync(
            capture => capture.Url.EndsWith("/json?again=1", StringComparison.Ordinal) && capture.State == CaptureState.Completed,
            timeout.Token);
        await Assert.That(second.Timings.ConnectionReused).IsTrue();
        await Assert.That(second.UpstreamTls).IsEqualTo(first.UpstreamTls);

        var postCapture = await proxy.WaitForCaptureAsync(
            capture => capture.Method == "POST" && capture.State == CaptureState.Completed, timeout.Token);
        await Assert.That(await CapturedBodies.TextAsync(postCapture.RequestBody!)).IsEqualTo("secret body");

        // Disposing the client closes the tunnel, which completes its own capture.
        var tunnel = await proxy.WaitForCaptureAsync(
            capture => capture.Kind == CaptureKind.Tunnel && capture.State == CaptureState.Completed, timeout.Token);
        await Assert.That(tunnel.IsInspected).IsTrue();
        await Assert.That(tunnel.TunnelReason).IsNull();
        await Assert.That(tunnel.Note).IsEqualTo(ConnectTunnel.InspectedNote);
        await Assert.That(tunnel.ClientTls).IsEqualTo(first.ClientTls);
        await Assert.That(tunnel.ClientProcess?.Id).IsEqualTo(
            OperatingSystem.IsWindows() || OperatingSystem.IsLinux() ? Environment.ProcessId : (int?)null);
        await Assert.That(first.ClientProcess).IsEqualTo(tunnel.ClientProcess);
        await Assert.That(second.ClientProcess).IsEqualTo(tunnel.ClientProcess);
    }

    [Test]
    public async Task ClassicalTls12ClientsAreStillInspected(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var overtureRoot = await proxy.EnableInspectionAsync(timeout.Token);

        using (var client = proxy.CreateClient(overtureRoot, SslProtocols.Tls12))
        {
            await Assert.That(await client.GetStringAsync(origin.Https("/json"), timeout.Token)).Contains("hello");
        }

        var capture = await proxy.WaitForCaptureAsync(
            item => item.Kind == CaptureKind.Http && item.State == CaptureState.Completed, timeout.Token);
        await Assert.That(capture.ClientTls!.Protocol).IsEqualTo("Tls12");

        // The upstream connection negotiates on its own, so the client's TLS version doesn't limit it.
        await Assert.That(capture.UpstreamTls).IsNotNull();
    }

    [Test]
    public async Task ExcludedHostsAreTunneledWithoutDecrypting(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var overtureRoot = await proxy.EnableInspectionAsync(timeout.Token, "127.0.0.1");

        using (var client = proxy.CreateClient(overtureRoot))
        {
            await Assert.That(await client.GetStringAsync(origin.Https("/json"), timeout.Token)).Contains("hello");
        }

        await Assert.That(proxy.PresentedIssuers.Distinct()).IsEquivalentTo(new[] { TestCertificate.Root.Subject });
        var tunnel = await proxy.WaitForCaptureAsync(
            capture => capture.Kind == CaptureKind.Tunnel && capture.State == CaptureState.Completed, timeout.Token);
        await Assert.That(tunnel.IsInspected).IsFalse();
        await Assert.That(tunnel.TunnelReason).Contains("127.0.0.1 is excluded");
        await Assert.That(proxy.Seen.OfType<CapturedExchange>().Any(capture => capture.Kind == CaptureKind.Http)).IsFalse();
    }

    [Test]
    public async Task UntrustedServerCertificatesAreRejected(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token, TestCertificate.CreateUntrusted());
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var overtureRoot = await proxy.EnableInspectionAsync(timeout.Token);

        using (var client = proxy.CreateClient(overtureRoot))
        {
            using var response = await client.GetAsync(origin.Https("/json"), timeout.Token);
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadGateway);
            await Assert.That(await response.Content.ReadAsStringAsync(timeout.Token)).Contains("certificate is not trusted");
        }

        var capture = await proxy.WaitForCaptureAsync(
            item => item.Kind == CaptureKind.Http && item.State == CaptureState.Failed, timeout.Token);
        await Assert.That(capture.StatusCode).IsEqualTo(502);
        await Assert.That(capture.Failure).StartsWith("The server's certificate is not trusted");
    }

    [Test]
    public async Task InvalidServerCertificatesAreAcceptedOnlyWhileTheirHostIsAllowed(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token, TestCertificate.CreateUntrusted());
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var overtureRoot = await proxy.EnableInspectionAsync(timeout.Token);
        using var client = proxy.CreateClient(overtureRoot);

        await proxy.SendAsync(new ConfigureInspection(true, [], ["127.0.0.1", "*.example.com"]), timeout.Token);
        var allowed = await proxy.NextAsync<InspectionChanged>(_ => true, timeout.Token);
        await Assert.That(allowed.InvalidCertificateHosts).IsEquivalentTo(new[] { "127.0.0.1" });
        await Assert.That(await client.GetStringAsync(origin.Https("/json"), timeout.Token)).Contains("hello");
        var capture = await proxy.WaitForCaptureAsync(
            item => item.Kind == CaptureKind.Http && item.State == CaptureState.Completed, timeout.Token);
        await Assert.That(capture.UpstreamTls!.CertificateProblem).StartsWith("The server's certificate is not trusted");

        // The client's tunnel is still open, but its server connection isn't used again.
        await proxy.SendAsync(new ConfigureInspection(true, [], []), timeout.Token);
        await proxy.NextAsync<InspectionChanged>(_ => true, timeout.Token);
        using var response = await client.GetAsync(origin.Https("/json"), timeout.Token);
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadGateway);
        await Assert.That(await response.Content.ReadAsStringAsync(timeout.Token))
            .Contains("add 127.0.0.1 to Allowed invalid certificates");
    }

    [Test]
    public async Task ClientsThatDoNotTrustOvertureSeeAnExplainedFailure(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var overtureRoot = await proxy.EnableInspectionAsync(timeout.Token);

        using (var client = proxy.CreateClient())
        {
            await Assert.That(() => client.GetStringAsync(origin.Https("/json"), timeout.Token))
                .Throws<HttpRequestException>();
        }

        var tunnel = await proxy.WaitForCaptureAsync(
            capture => capture.Kind == CaptureKind.Tunnel && capture.State == CaptureState.Failed, timeout.Token);
        await Assert.That(tunnel.Failure).Contains("exclude 127.0.0.1 from HTTPS inspection");
    }

    [Test]
    public async Task TunnelsClosedWithoutARequestAreNotReportedAsTrustFailures(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var overtureRoot = await proxy.EnableInspectionAsync(timeout.Token);
        var authority = origin.Https("/").Authority;

        // Like a browser's connection opened in advance: it completes TLS, then closes without using it.
        using (var connect = await RawHttp.ConnectAsync(proxy.Listening.Port, timeout.Token))
        {
            await connect.SendAsync($"CONNECT {authority} HTTP/1.1\r\nHost: {authority}\r\n\r\n", timeout.Token);
            await Assert.That(await connect.ReadHeadAsync(timeout.Token)).StartsWith("HTTP/1.1 200 ");
            await using var tls = new SslStream(connect.Stream, leaveInnerStreamOpen: true);
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "127.0.0.1",
                RemoteCertificateValidationCallback = proxy.CreateValidator(overtureRoot)
            }, timeout.Token);
            await tls.ShutdownAsync();

            // A browser keeps reading, so it takes in what the server sends after the handshake, such as TLS 1.3
            // session tickets. A socket closed with those unread resets the connection, which the proxy may see
            // before the close and rightly reports as a failure.
            await ReadUntilClosedAsync(tls, timeout.Token);
        }

        var tunnel = await proxy.WaitForCaptureAsync(
            capture => capture.Kind == CaptureKind.Tunnel && capture.State != CaptureState.InProgress, timeout.Token);
        await Assert.That(tunnel.State).IsEqualTo(CaptureState.Completed);
        await Assert.That(tunnel.Failure).IsNull();
        await Assert.That(tunnel.Note).IsEqualTo(ConnectTunnel.NoRequestNote);
        await Assert.That(tunnel.ClientTls).IsNotNull();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task WebSocketsPassThrough(bool secure, CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var overtureRoot = await proxy.EnableInspectionAsync(timeout.Token);

        var target = new UriBuilder(secure ? origin.Https("/ws") : origin.Http("/ws"))
        {
            Scheme = secure ? "wss" : "ws"
        }.Uri;
        using (var socket = new ClientWebSocket())
        {
            socket.Options.Proxy = new WebProxy(proxy.ProxyAddress, BypassOnLocal: false);
            socket.Options.RemoteCertificateValidationCallback = proxy.CreateValidator(overtureRoot);
            await socket.ConnectAsync(target, timeout.Token);

            await socket.SendAsync("ping"u8.ToArray(), WebSocketMessageType.Text, endOfMessage: true, timeout.Token);
            var buffer = new byte[64];
            var received = await socket.ReceiveAsync(buffer, timeout.Token);
            await Assert.That(Encoding.UTF8.GetString(buffer, 0, received.Count)).IsEqualTo("ping");
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token);
        }

        if (secure)
        {
            // Inside an inspected tunnel the handshake is captured, and the upgraded traffic is relayed.
            var upgrade = await proxy.WaitForCaptureAsync(
                capture => capture.Kind == CaptureKind.Http && capture.State == CaptureState.Completed, timeout.Token);
            await Assert.That(upgrade.StatusCode).IsEqualTo(101);
            await Assert.That(upgrade.Url).IsEqualTo(origin.Https("/ws").AbsoluteUri);
            await Assert.That(upgrade.Note).IsEqualTo(HttpForwarder.UpgradedNote);
            await Assert.That(upgrade.BytesSent > 0 && upgrade.BytesReceived > 0).IsTrue();
        }
        else
        {
            // Clients tunnel plain WebSockets through proxies, and nothing in the tunnel starts TLS.
            var tunnel = await proxy.WaitForCaptureAsync(
                capture => capture.Kind == CaptureKind.Tunnel && capture.State == CaptureState.Completed, timeout.Token);
            await Assert.That(tunnel.TunnelReason).IsEqualTo(ConnectTunnel.NotTlsReason);
        }
    }

    [Test]
    public async Task CertificateAuthorityIsCreatedOnRequestAndRemovedCompletely(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);

        // Nothing is created until setup asks for it.
        var initial = await proxy.NextAsync<InspectionChanged>(_ => true, timeout.Token);
        await Assert.That(initial.Authority).IsNull();
        await Assert.That(initial.Enabled).IsFalse();
        var authorityDirectory = Path.Combine(proxy.DataDirectory, "ca");
        await Assert.That(Directory.Exists(authorityDirectory)).IsFalse();

        await proxy.SendAsync(new PrepareCertificateAuthority(), timeout.Token);
        var prepared = await proxy.NextAsync<InspectionChanged>(_ => true, timeout.Token);
        var authority = prepared.Authority!;
        await Assert.That(prepared.Enabled).IsFalse();
        await Assert.That(authority.CertificatePath).StartsWith(authorityDirectory);
        await Assert.That(authority.Sha256Fingerprint.Length).IsEqualTo(64);
        await Assert.That(authority.NotAfter > DateTimeOffset.UtcNow.AddYears(4)).IsTrue();
        await Assert.That(Directory.GetFiles(authorityDirectory).Length).IsEqualTo(2);

        using (var root = X509Certificate2.CreateFromPem(await File.ReadAllTextAsync(authority.CertificatePath, timeout.Token)))
        {
            await Assert.That(root.Thumbprint).IsEqualTo(authority.Thumbprint);
            await Assert.That(root.HasPrivateKey).IsFalse();
            var constraints = root.Extensions.OfType<X509BasicConstraintsExtension>().Single();
            await Assert.That(constraints.CertificateAuthority).IsTrue();
        }

        // Inspection reuses the prepared authority rather than creating another.
        using (var overtureRoot = await proxy.EnableInspectionAsync(timeout.Token))
        {
            await Assert.That(overtureRoot.Thumbprint).IsEqualTo(authority.Thumbprint);
        }

        await proxy.SendAsync(new DeleteCertificateAuthority(), timeout.Token);
        var deleted = await proxy.NextAsync<InspectionChanged>(_ => true, timeout.Token);
        await Assert.That(deleted.Authority).IsNull();
        await Assert.That(deleted.Enabled).IsFalse();
        await Assert.That(deleted.Error).IsNull();
        await Assert.That(Directory.Exists(authorityDirectory) && Directory.EnumerateFiles(authorityDirectory).Any()).IsFalse();

        // Without the authority, HTTPS is relayed without decrypting again.
        using (var client = proxy.CreateClient())
        {
            await Assert.That(await client.GetStringAsync(origin.Https("/json"), timeout.Token)).Contains("hello");
        }

        var tunnel = await proxy.WaitForCaptureAsync(
            capture => capture.Kind == CaptureKind.Tunnel && capture.State == CaptureState.Completed, timeout.Token);
        await Assert.That(tunnel.TunnelReason).IsEqualTo(ConnectTunnel.NotInspectedReason);
    }

    private static CancellationTokenSource Timeout(CancellationToken cancellationToken)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        return timeout;
    }

    /// <summary>Reads and drops what the peer sends until it closes the connection.</summary>
    private static async Task ReadUntilClosedAsync(SslStream tls, CancellationToken cancellationToken)
    {
        var buffer = new byte[4096];
        try
        {
            while (await tls.ReadAsync(buffer, cancellationToken) > 0)
            {
            }
        }
        catch (IOException)
        {
            // The proxy has decided about the tunnel before it closes the connection, however it closes it.
        }
    }

    [Test]
    public async Task CertificateStorageFailuresKeepInspectionOffAndSayWhy(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);

        // A data "folder" that is a file can't hold the authority, like a folder without write access.
        var blocked = Path.Combine(TestEnvironment.CreateDataDirectory(), "not-a-folder");
        await File.WriteAllTextAsync(blocked, "occupied", timeout.Token);
        await using var proxy = ProxyHarness.Launch(port: 0, blocked);
        await proxy.NextAsync<ProxyListening>(_ => true, timeout.Token);

        await proxy.SendAsync(new ConfigureInspection(true, [], []), timeout.Token);
        var changed = await proxy.NextAsync<InspectionChanged>(change => change.Error is not null, timeout.Token);
        await Assert.That(changed.Enabled).IsFalse();
        await Assert.That(changed.Authority).IsNull();
        await Assert.That(changed.Error).StartsWith("Overture could not read or write its certificate files.");
        await proxy.WaitForDiagnosticAsync("Certificate authority storage failed", timeout.Token);
    }

    [Test]
    public async Task NonAsciiHeaderValuesSurviveInspection(CancellationToken cancellationToken)
    {
        using var timeout = Timeout(cancellationToken);
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        await using var proxy = await ProxyHarness.StartAsync(timeout.Token);
        using var overtureRoot = await proxy.EnableInspectionAsync(timeout.Token);
        const string value = "Pivoňka žluťoučký";

        // HttpClient sends only ASCII header values unless told otherwise; old libcurl sends whatever it is given.
        using var handler = new SocketsHttpHandler
        {
            Proxy = new WebProxy(proxy.ProxyAddress),
            SslOptions = { RemoteCertificateValidationCallback = proxy.CreateValidator(overtureRoot) },
            RequestHeaderEncodingSelector = (_, _) => Encoding.UTF8,
            ResponseHeaderEncodingSelector = (_, _) => Encoding.UTF8
        };
        using (var client = new HttpClient(handler))
        using (var request = new HttpRequestMessage(HttpMethod.Get, origin.Https("/header")))
        {
            request.Headers.TryAddWithoutValidation(LoopbackOrigin.EchoedHeader, value);
            using var response = await client.SendAsync(request, timeout.Token);
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(response.Headers.GetValues(LoopbackOrigin.EchoedResponseHeader).Single()).IsEqualTo(value);
            await Assert.That(await response.Content.ReadAsStringAsync(timeout.Token)).IsEqualTo(value);
        }

        var capture = await proxy.WaitForCaptureAsync(
            item => item.Url == origin.Https("/header").AbsoluteUri && item.State == CaptureState.Completed, timeout.Token);
        await Assert.That(capture.RequestHeaders).Contains(new CapturedHeader(LoopbackOrigin.EchoedHeader, value));
    }
}
