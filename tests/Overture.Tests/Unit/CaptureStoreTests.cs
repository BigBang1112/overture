using Overture.Contracts.Agents;
using Overture.Contracts.Captures;
using Overture.Desktop.Capture;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class CaptureStoreTests
{
    [Test]
    public async Task Apply_CapturesOfALaterProxyRun_NumbersThemAfterTheEarlierOnes()
    {
        // Arrange
        var store = new CaptureStore();
        store.BeginRun();
        store.Apply(Capture(1));
        store.Apply(Capture(2));

        // Act
        store.BeginRun();
        store.Apply(Capture(1));
        store.Apply(Capture(1) with { State = CaptureState.Completed });

        // Assert
        await Assert.That(store.Captures.Select(capture => capture.Id)).IsEquivalentTo(
            [1L, 2L, 3L], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(store.Find(3, out var latest)).IsEqualTo(CaptureLookup.Found);
        await Assert.That(latest!.State).IsEqualTo(CaptureState.Completed);
    }

    [Test]
    public async Task Apply_SnapshotsOfOneExchange_RaisesAddedOnceThenUpdated()
    {
        // Arrange
        var store = new CaptureStore();
        var events = new List<string>();
        store.Added += (_, capture) => events.Add($"added {capture.Id}");
        store.Updated += (_, capture) => events.Add($"updated {capture.Id} {capture.State}");

        // Act
        store.Apply(Capture(1));
        store.Apply(Capture(1) with { State = CaptureState.Completed });

        // Assert
        await Assert.That(events).IsEquivalentTo(
            ["added 1", "updated 1 Completed"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task Clear_ThenLateSnapshot_IgnoresItAndReportsTheCaptureAsCleared()
    {
        // Arrange
        var store = new CaptureStore();
        store.Apply(Capture(1));
        store.Share([1], AgentDetail.Headers);
        var cleared = 0;
        store.Cleared += (_, _) => cleared++;

        // Act
        store.Clear();
        store.Apply(Capture(1) with { State = CaptureState.Completed });

        // Assert
        await Assert.That(cleared).IsEqualTo(1);
        await Assert.That(store.Count).IsEqualTo(0);
        await Assert.That(store.Find(1, out _)).IsEqualTo(CaptureLookup.Cleared);
        await Assert.That(store.Find(2, out _)).IsEqualTo(CaptureLookup.Unknown);
        await Assert.That(store.SharedDetail(1)).IsNull();
    }

    [Test]
    public async Task Share_KnownAndUnknownIds_SharesOnlyKnownCapturesAndReportsThem()
    {
        // Arrange
        var store = new CaptureStore();
        store.Apply(Capture(1));
        store.Apply(Capture(2));
        IReadOnlyList<long>? reported = null;
        store.SharingChanged += (_, ids) => reported = ids;

        // Act
        store.Share([2, 9], AgentDetail.Summary);

        // Assert
        await Assert.That(reported).IsEquivalentTo([2L]);
        await Assert.That(store.SharedDetail(1)).IsNull();
        await Assert.That(store.SharedDetail(2)).IsEqualTo(AgentDetail.Summary);
    }

    [Test]
    public async Task Apply_SnapshotWithLongerBody_CountsOnlyTheLatestBodies()
    {
        // Arrange
        var store = new CaptureStore();
        store.Apply(Capture(1) with { ResponseBody = new CapturedBody(10, IsComplete: false) });

        // Act
        store.Apply(Capture(1) with { ResponseBody = new CapturedBody(25, IsComplete: true) });
        store.Apply(Capture(2) with { RequestBody = new CapturedBody(5, IsComplete: true) });

        // Assert
        await Assert.That(store.BodyBytes).IsEqualTo(30);
    }

    [Test]
    public async Task EndRun_ExchangesInProgress_EndsThemAndLeavesFinishedOnes()
    {
        // Arrange
        var store = new CaptureStore();
        store.Apply(Capture(1) with { ResponseBody = new CapturedBody(10, IsComplete: false) });
        store.Apply(Capture(2) with { Kind = CaptureKind.Tunnel, StatusCode = 200 });
        store.Apply(Capture(3) with { State = CaptureState.Completed });

        // Act
        store.EndRun();

        // Assert
        store.Find(1, out var request);
        store.Find(2, out var tunnel);
        store.Find(3, out var finished);
        await Assert.That(request!.State).IsEqualTo(CaptureState.Failed);
        await Assert.That(request.Failure).Contains("proxy stopped");
        await Assert.That(request.ResponseBody!.IsInterrupted).IsTrue();
        await Assert.That(request.Timings.TotalMilliseconds).IsNotNull();
        await Assert.That(tunnel!.State).IsEqualTo(CaptureState.Completed);
        await Assert.That(finished!.Timings.TotalMilliseconds).IsNull();
    }

    [Test]
    public async Task EndRun_OpenWebSocket_CompletesIt()
    {
        // Arrange
        var store = new CaptureStore();
        store.Apply(Capture(1) with { StatusCode = 101 });

        // Act
        store.EndRun();

        // Assert
        store.Find(1, out var upgraded);
        await Assert.That(upgraded!.State).IsEqualTo(CaptureState.Completed);
        await Assert.That(upgraded.Failure).IsNull();
        await Assert.That(upgraded.Timings.TotalMilliseconds).IsNotNull();
    }

    private static CapturedExchange Capture(long id)
    {
        return new CapturedExchange
        {
            Id = id,
            Kind = CaptureKind.Http,
            State = CaptureState.InProgress,
            StartedAt = DateTimeOffset.UnixEpoch,
            Method = "GET",
            Url = $"http://example.test/{id}"
        };
    }
}
