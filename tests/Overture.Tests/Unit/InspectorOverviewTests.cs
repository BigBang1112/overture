using System.Globalization;
using Overture.Contracts.Captures;
using Overture.Desktop.Inspector;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class InspectorOverviewTests
{
    private static readonly CapturedTls Tls = new("Tls13", "TLS_AES_128_GCM_SHA256");

    [Test]
    public async Task Fields_DecryptedRequest_NamesEachTlsSideAndTheTimedHandshake()
    {
        // Arrange
        var capture = Capture(CaptureKind.Http) with
        {
            IsInspected = true,
            ClientTls = Tls,
            UpstreamTls = Tls,
            Timings = new CaptureTimings { TlsHandshakeMilliseconds = 12 }
        };

        // Act
        var labels = await LabelsAsync(capture);

        // Assert
        await Assert.That(labels).Contains("TLS with client").And.Contains("TLS with server")
            .And.Contains("TLS handshake with server");
        await Assert.That(labels).DoesNotContain("HTTPS").And.DoesNotContain("Key exchange")
            .And.DoesNotContain("TLS handshake");
    }

    [Test]
    public async Task Fields_AllowedInvalidCertificate_SaysWhatIsWrongWithIt()
    {
        // Arrange
        var capture = Capture(CaptureKind.Http) with
        {
            UpstreamTls = Tls with { CertificateProblem = "The server's certificate is not valid for api.example.com." }
        };

        // Act
        var inspector = InspectorViewModel.Create(capture);
        await inspector.StartLoading(CancellationToken.None);

        // Assert
        await Assert.That(inspector.Fields.Single(field => field.Label == "Server certificate").Value)
            .IsEqualTo("Invalid, but allowed in Settings. The server's certificate is not valid for api.example.com.");
    }

    [Test]
    public async Task Fields_ClientLeftBeforeTheResponse_SaysSoAndStopsWaiting()
    {
        // Arrange
        var capture = Capture(CaptureKind.Http) with
        {
            State = CaptureState.Failed,
            FailureKind = FailureKind.ClientClosed,
            StatusCode = null
        };

        // Act
        var inspector = InspectorViewModel.Create(capture);

        // Assert
        await Assert.That(inspector.Fields[0].Value).IsEqualTo("Client disconnected");
        await Assert.That(inspector.ResponseBody.Note).IsEqualTo("No response.");
        await Assert.That(inspector.ResponseRaw).IsEqualTo("No response.");
    }

    [Test]
    public async Task Fields_DecryptedTunnel_CountsBytesOnTheClientSide()
    {
        // Arrange
        var capture = Capture(CaptureKind.Tunnel) with
        {
            IsInspected = true,
            ClientTls = Tls,
            BytesSent = 2048,
            BytesReceived = 4096
        };

        // Act
        var labels = await LabelsAsync(capture);

        // Assert
        await Assert.That(labels).Contains("Sent by client").And.Contains("Received by client");
        await Assert.That(labels).DoesNotContain("Sent to server").And.DoesNotContain("Received from server");
    }

    [Test]
    public async Task Fields_ThrottledRequest_SaysWhichLimitsSlowedItDown()
    {
        // Arrange
        var capture = Capture(CaptureKind.Http) with
        {
            Throttle = new CapturedThrottle("*.example.com", new Contracts.Throttling.NetworkLimits(2_000, 400, 0))
        };
        var inspector = InspectorViewModel.Create(capture);

        // Act
        await inspector.StartLoading(CancellationToken.None);

        // Assert
        var field = inspector.Fields.Single(item => item.Label == "Slow network");
        await Assert.That(field.Value)
            .IsEqualTo("2,000 ms latency · 400 kbit/s down, the limits for *.example.com");
    }

    [Test]
    public async Task Create_BodyStillToRead_ShowsNothingRatherThanLoading()
    {
        // Arrange
        var capture = Capture(CaptureKind.Http) with
        {
            ResponseBody = CapturedBodies.Write("hello"u8.ToArray(), "quiet-loading")
        };

        // Act: before loading starts, as a fast read would leave it until it finishes.
        var inspector = InspectorViewModel.Create(capture);

        // Assert
        await Assert.That(inspector.ResponseBody).IsEqualTo(BodyView.Blank);
        await Assert.That(inspector.ResponseNote).IsNull();
        await Assert.That(inspector.Fields.Any(field => field.Value.Contains("Loading", StringComparison.Ordinal))).IsFalse();

        await inspector.StartLoading(CancellationToken.None);
        await Assert.That(inspector.ResponseBody.Text).IsEqualTo("hello");
    }

    [Test]
    public async Task FormatStarted_SameDay_ShowsTimeOnly()
    {
        // Arrange
        var now = DateTimeOffset.Now;

        // Act
        var started = InspectorViewModel.FormatStarted(now, now);

        // Assert
        await Assert.That(started).IsEqualTo(now.ToString("HH:mm:ss.fff", CultureInfo.CurrentCulture));
    }

    [Test]
    public async Task FormatStarted_EarlierDay_IncludesTheDate()
    {
        // Arrange
        var now = DateTimeOffset.Now;
        var yesterday = now.AddDays(-1);

        // Act
        var started = InspectorViewModel.FormatStarted(yesterday, now);

        // Assert
        await Assert.That(started).StartsWith(yesterday.ToString("d", CultureInfo.CurrentCulture) + " ");
    }

    private static async Task<IReadOnlyList<string>> LabelsAsync(CapturedExchange capture)
    {
        var inspector = InspectorViewModel.Create(capture);
        await inspector.StartLoading(CancellationToken.None);
        return inspector.Fields.Select(field => field.Label).ToArray();
    }

    private static CapturedExchange Capture(CaptureKind kind)
    {
        return new CapturedExchange
        {
            Id = 1,
            Kind = kind,
            State = CaptureState.Completed,
            StartedAt = DateTimeOffset.UnixEpoch,
            Method = kind == CaptureKind.Tunnel ? "CONNECT" : "GET",
            Url = kind == CaptureKind.Tunnel ? "api.example.com:443" : "https://api.example.com/items",
            StatusCode = 200
        };
    }
}
