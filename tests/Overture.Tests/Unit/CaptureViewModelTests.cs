using System.Collections.Specialized;
using System.IO.Compression;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Overture.Contracts.Captures;
using Overture.Desktop.Capture;
using Overture.Desktop.Inspection;
using Overture.Desktop.Settings;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class CaptureViewModelTests
{
    [Test]
    public async Task Apply_SelectedCaptureCompletes_UpdatesSameRowAndInspector()
    {
        // Arrange
        var view = CreateView();
        var initial = CreateCapture();
        view.Apply(initial);
        var row = view.Requests.Single();
        view.SelectedRequest = row;
        var response = "completed capture payload"u8.ToArray();
        var completed = initial with
        {
            State = CaptureState.Completed,
            StatusCode = 200,
            ResponseHeaders = [new CapturedHeader("Content-Type", "text/plain; charset=utf-8")],
            ResponseBody = CapturedBodies.Write(response, "completed-capture")
        };

        // Act
        view.Apply(completed);
        await view.InspectorReady;

        // Assert
        await Assert.That(view.Requests.Count).IsEqualTo(1);
        await Assert.That(ReferenceEquals(view.Requests.Single(), row)).IsTrue();
        await Assert.That(ReferenceEquals(view.SelectedRequest, row)).IsTrue();
        await Assert.That(row.Capture.State).IsEqualTo(CaptureState.Completed);
        await Assert.That(view.Inspector?.ResponseRaw).Contains("completed capture payload");
    }

    [Test]
    public async Task FilterText_SelectedCaptureNoLongerMatches_ClearsSelectionAndInspector()
    {
        // Arrange
        var view = CreateView();
        view.Apply(CreateCapture());
        view.SelectedRequest = view.Requests.Single();

        // Act
        view.FilterText = "does-not-match";

        // Assert
        await Assert.That(view.Requests).IsEmpty();
        await Assert.That(view.SelectedRequest).IsNull();
        await Assert.That(view.Inspector).IsNull();
        await Assert.That(view.HasInspector).IsFalse();
    }

    [Test]
    [Arguments("firefox", "1")]
    [Arguments("PROCESS: FIREFOX", "1")]
    [Arguments("process:200", "2")]
    [Arguments("process:20", "")]
    [Arguments("process:unknown", "3")]
    public async Task FilterText_ProcessFilter_ReturnsOnlyMatchingRows(string filter, string expected)
    {
        // Arrange
        var view = CreateView();
        view.Apply(CreateCapture(1) with { ClientProcess = new CapturedClientProcess(1234, "Firefox"), StatusCode = 200 });
        view.Apply(CreateCapture(2) with { ClientProcess = new CapturedClientProcess(200, null) });
        view.Apply(CreateCapture(3) with { Url = "http://example.test/unknown" });

        // Act
        view.FilterText = filter;

        // Assert
        await Assert.That(Ids(view)).IsEqualTo(expected);
    }

    [Test]
    public async Task Apply_NewCaptures_ListsOldestFirst()
    {
        // Arrange
        var view = CreateView();

        // Act
        view.Apply(CreateCapture(1));
        view.Apply(CreateCapture(2));
        view.Apply(CreateCapture(3));

        // Assert
        await Assert.That(Ids(view)).IsEqualTo("1,2,3");
    }

    [Test]
    public async Task Apply_AwaitedResendArrives_SelectsItOnce()
    {
        // Arrange
        var view = CreateView();
        view.Apply(CreateCapture(1));
        view.SelectedRequest = view.Requests[0];
        view.SelectWhenResent(5);

        // Act
        view.Apply(CreateCapture(2) with { ResendId = 4 });
        var beforeArrival = view.SelectedRequest?.Capture.Id;
        view.Apply(CreateCapture(3) with { ResendId = 5 });
        var onArrival = view.SelectedRequest?.Capture.Id;
        view.SelectedRequest = view.Requests[0];
        view.Apply(CreateCapture(3) with { ResendId = 5, State = CaptureState.Completed });

        // Assert
        await Assert.That(beforeArrival).IsEqualTo(1);
        await Assert.That(onArrival).IsEqualTo(3);
        await Assert.That(view.SelectedRequest?.Capture.Id).IsEqualTo(1);
    }

    [Test]
    public async Task Apply_UpdateStopsMatchingFilter_RemovesOnlyThatRow()
    {
        // Arrange
        var view = CreateView();
        view.Apply(CreateCapture(1));
        view.Apply(CreateCapture(2));
        view.Apply(CreateCapture(3));
        view.FilterText = "…";
        var changes = new List<NotifyCollectionChangedAction>();
        ((INotifyCollectionChanged)view.Requests).CollectionChanged += (_, e) => changes.Add(e.Action);

        // Act
        view.Apply(CreateCapture(2) with { State = CaptureState.Completed, StatusCode = 200 });

        // Assert
        await Assert.That(changes).IsEquivalentTo(new[] { NotifyCollectionChangedAction.Remove });
        await Assert.That(Ids(view)).IsEqualTo("1,3");
    }

    [Test]
    public async Task Apply_ManyRequests_KeepsEveryRequest()
    {
        // Arrange
        var view = CreateView();
        view.Apply(CreateCapture(1));
        var selected = view.Requests.Single();
        view.SelectedRequest = selected;

        // Act
        for (var id = 2; id <= 2_000; id++)
        {
            view.Apply(CreateCapture(id));
        }

        // Assert
        await Assert.That(view.Requests.Count).IsEqualTo(2_000);
        await Assert.That(ReferenceEquals(view.Requests[0], selected)).IsTrue();
        await Assert.That(view.SummaryText).IsEqualTo("2000 requests");
    }

    [Test]
    public async Task Clear_RequestsWithBodies_DeletesBodyFiles()
    {
        // Arrange
        var view = CreateView();
        var body = CapturedBodies.Write("to be cleared"u8.ToArray(), "cleared-body");
        view.Apply(CreateCapture() with { State = CaptureState.Completed, StatusCode = 200, ResponseBody = body });

        // Act
        view.Clear();

        // Assert
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (File.Exists(body.File) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        await Assert.That(File.Exists(body.File)).IsFalse();
        await Assert.That(view.SummaryText).IsEqualTo("0 requests");
    }

    [Test]
    public async Task Clear_ThenSnapshotOfEarlierCapture_IgnoresSnapshot()
    {
        // Arrange
        var view = CreateView();
        view.Apply(CreateCapture(1));
        view.SelectedRequest = view.Requests.Single();

        // Act
        view.Clear();
        view.Apply(CreateCapture(1) with { State = CaptureState.Completed, StatusCode = 200 });
        view.Apply(CreateCapture(2));

        // Assert
        await Assert.That(Ids(view)).IsEqualTo("2");
        await Assert.That(view.SelectedRequest).IsNull();
        await Assert.That(view.SummaryText).IsEqualTo("1 request");
    }

    [Test]
    public async Task SummaryText_FilterApplied_CountsVisibleOfTotal()
    {
        // Arrange
        var view = CreateView();
        view.Apply(CreateCapture(1));
        view.Apply(CreateCapture(2) with { Url = "http://other.test/" });

        // Act
        view.FilterText = "other";

        // Assert
        await Assert.That(view.SummaryText).IsEqualTo("1 of 2 requests");
    }

    [Test]
    [Arguments("token", "token")]
    [Arguments("process:firefox", null)]
    [Arguments("  ", null)]
    public async Task SearchHighlight_FilterText_MarksOnlyTextThatContentCanMatch(string filter, string? expected)
    {
        // Arrange
        var view = CreateView();

        // Act
        view.FilterText = filter;

        // Assert
        await Assert.That(view.SearchHighlight).IsEqualTo(expected);
    }

    [Test]
    public async Task FilterText_SearchingHeadersAndBodies_ListsHeaderMatchesAtOnceAndBodyMatchesOnceFound()
    {
        // Arrange
        var view = CreateView();
        view.Apply(Completed(1) with { ResponseBody = CapturedBodies.Write("unrelated"u8.ToArray(), "search") });
        view.Apply(Completed(2) with { ResponseHeaders = [new("Set-Cookie", "session=tok-123")] });
        view.Apply(Completed(3) with
        {
            ResponseHeaders = [new("Content-Type", "application/json"), new("Content-Encoding", "gzip")],
            ResponseBody = CapturedBodies.Write(Gzip("{\"access_token\":\"TOK-123\"}"), "search")
        });
        view.Apply(Completed(4) with { RequestBody = CapturedBodies.Write("token=tok-123"u8.ToArray(), "search") });
        view.SearchesHeadersAndBodies = true;

        // Act
        view.FilterText = "tok-123";
        var atOnce = Ids(view);
        await view.BodySearch;

        // Assert
        await Assert.That(atOnce).IsEqualTo("2");
        await Assert.That(Ids(view)).IsEqualTo("2,3,4");
        await Assert.That(view.IsSearchingBodies).IsFalse();
    }

    [Test]
    public async Task FilterText_HeadersAndBodiesOff_IgnoresThem()
    {
        // Arrange
        var view = CreateView();
        view.Apply(Completed(1) with { RequestHeaders = [new("Authorization", "Bearer tok-123")] });
        view.Apply(Completed(2) with { ResponseBody = CapturedBodies.Write("tok-123"u8.ToArray(), "search") });

        // Act
        view.FilterText = "tok-123";
        await view.BodySearch;

        // Assert
        await Assert.That(Ids(view)).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Apply_RequestFinishesDuringABodySearch_SearchesItToo()
    {
        // Arrange
        var view = CreateView();
        view.SearchesHeadersAndBodies = true;
        view.FilterText = "needle";
        view.Apply(CreateCapture(1));

        // Act
        view.Apply(Completed(1) with { ResponseBody = CapturedBodies.Write("a needle in here"u8.ToArray(), "search") });
        await WaitUntilAsync(() => Ids(view) == "1");

        // Assert
        await Assert.That(view.Requests.Single().Capture.Id).IsEqualTo(1);
    }

    [Test]
    public async Task FilterText_ChangedDuringABodySearch_DropsTheEarlierMatches()
    {
        // Arrange
        var view = CreateView();
        view.SearchesHeadersAndBodies = true;
        view.Apply(Completed(1) with { ResponseBody = CapturedBodies.Write("first"u8.ToArray(), "search") });
        view.FilterText = "first";
        await view.BodySearch;

        // Act
        view.FilterText = "second";
        await view.BodySearch;

        // Assert
        await Assert.That(Ids(view)).IsEqualTo(string.Empty);
        await Assert.That(view.EmptyText).IsEqualTo("No requests match the filter.");
    }

    private static CapturedExchange Completed(long id)
    {
        return CreateCapture(id) with { State = CaptureState.Completed, StatusCode = 200 };
    }

    private static byte[] Gzip(string text)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest))
        {
            gzip.Write(Encoding.UTF8.GetBytes(text));
        }

        return output.ToArray();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(20, timeout.Token);
        }
    }

    private static string Ids(CaptureViewModel view)
    {
        return string.Join(',', view.Requests.Select(request => request.Capture.Id));
    }

    private static CaptureViewModel CreateView()
    {
        var logger = NullLogger.Instance;
        var file = Path.Combine(TestEnvironment.Root, "capture-view-model", "settings.json");
        var inspection = new InspectionViewModel(new SettingsStore(logger, file), new FakeCertificateTrust(), logger);
        return new CaptureViewModel(inspection);
    }

    private static CapturedExchange CreateCapture(long id = 1)
    {
        return new CapturedExchange
        {
            Id = id,
            Kind = CaptureKind.Http,
            State = CaptureState.InProgress,
            StartedAt = DateTimeOffset.UnixEpoch,
            Method = "GET",
            Url = "http://example.test/sample"
        };
    }
}
