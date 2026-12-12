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
        var row = view.Sessions.Single();
        view.SelectedSession = row;
        var response = "completed capture payload"u8.ToArray();
        var completed = initial with
        {
            State = CaptureState.Completed,
            StatusCode = 200,
            ResponseHeaders = [new CapturedHeader("Content-Type", "text/plain; charset=utf-8")],
            ResponseBody = new CapturedBody(response, response.Length, IsComplete: true)
        };

        // Act
        view.Apply(completed);

        // Assert
        await Assert.That(view.Sessions.Count).IsEqualTo(1);
        await Assert.That(ReferenceEquals(view.Sessions.Single(), row)).IsTrue();
        await Assert.That(ReferenceEquals(view.SelectedSession, row)).IsTrue();
        await Assert.That(row.Capture.State).IsEqualTo(CaptureState.Completed);
        await Assert.That(view.Inspector?.ResponseRaw).Contains("completed capture payload");
    }

    [Test]
    public async Task FilterText_SelectedCaptureNoLongerMatches_ClearsSelectionAndInspector()
    {
        // Arrange
        var view = CreateView();
        view.Apply(CreateCapture());
        view.SelectedSession = view.Sessions.Single();

        // Act
        view.FilterText = "does-not-match";

        // Assert
        await Assert.That(view.Sessions).IsEmpty();
        await Assert.That(view.SelectedSession).IsNull();
        await Assert.That(view.Inspector).IsNull();
        await Assert.That(view.HasInspector).IsFalse();
    }

    private static CaptureViewModel CreateView()
    {
        var logger = NullLogger.Instance;
        var file = Path.Combine(TestEnvironment.Root, "capture-view-model", "settings.json");
        var inspection = new InspectionViewModel(new SettingsStore(logger, file), new FakeCertificateTrust(), logger);
        return new CaptureViewModel(inspection);
    }

    private static CapturedExchange CreateCapture()
    {
        return new CapturedExchange
        {
            Id = 1,
            Kind = CaptureKind.Http,
            State = CaptureState.InProgress,
            StartedAt = DateTimeOffset.UnixEpoch,
            Method = "GET",
            Url = "http://example.test/sample"
        };
    }
}
