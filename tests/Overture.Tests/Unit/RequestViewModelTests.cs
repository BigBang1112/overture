using Overture.Contracts.Captures;
using Overture.Desktop.Capture;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class RequestViewModelTests
{
    [Test]
    [Arguments(CaptureState.InProgress)]
    [Arguments(CaptureState.Completed)]
    public async Task IsSecondary_InspectedTunnel_ReturnsTrue(CaptureState state)
    {
        // Arrange
        var row = new RequestViewModel(Tunnel(state, isInspected: true));

        // Act
        var secondary = row.IsSecondary;

        // Assert
        await Assert.That(secondary).IsTrue();
    }

    [Test]
    public async Task IsSecondary_TunnelNotInspected_ReturnsFalse()
    {
        // Arrange
        var row = new RequestViewModel(Tunnel(CaptureState.Completed, isInspected: false));

        // Act
        var secondary = row.IsSecondary;

        // Assert
        await Assert.That(secondary).IsFalse();
    }

    [Test]
    public async Task IsSecondary_FailedTunnel_ReturnsFalse()
    {
        // Arrange
        var row = new RequestViewModel(Tunnel(CaptureState.Failed, isInspected: false) with
        {
            Failure = "The TLS handshake with the client failed."
        });

        // Act
        var secondary = row.IsSecondary;

        // Assert
        await Assert.That(secondary).IsFalse();
    }

    [Test]
    public async Task IsSecondary_InspectedHttpRequest_ReturnsFalse()
    {
        // Arrange
        var row = new RequestViewModel(Tunnel(CaptureState.Completed, isInspected: true) with
        {
            Kind = CaptureKind.Http,
            Method = "GET",
            Url = "https://api.example.com/items"
        });

        // Act
        var secondary = row.IsSecondary;

        // Assert
        await Assert.That(secondary).IsFalse();
    }

    [Test]
    [Arguments(FailureKind.ClientClosed, "Aborted")]
    [Arguments(FailureKind.ServerClosed, "Dropped")]
    [Arguments(FailureKind.TimedOut, "Timeout")]
    [Arguments(null, "Failed")]
    public async Task StatusText_FailedRequest_SaysWhatEndedItAndStillMatchesFailed(FailureKind? kind, string expected)
    {
        // Arrange
        var row = new RequestViewModel(Tunnel(CaptureState.Failed, isInspected: false) with { FailureKind = kind });

        // Act
        var status = row.StatusText;

        // Assert
        await Assert.That(status).IsEqualTo(expected);
        await Assert.That(row.Matches("failed")).IsTrue();
        await Assert.That(row.Matches(expected)).IsTrue();
    }

    private static CapturedExchange Tunnel(CaptureState state, bool isInspected)
    {
        return new CapturedExchange
        {
            Id = 1,
            Kind = CaptureKind.Tunnel,
            State = state,
            StartedAt = DateTimeOffset.UnixEpoch,
            Method = "CONNECT",
            Url = "api.example.com:443",
            StatusCode = 200,
            IsInspected = isInspected
        };
    }
}
