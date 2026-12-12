using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.Logging.Abstractions;
using Overture.Contracts.Captures;
using Overture.Desktop.Capture;
using Overture.Desktop.Inspection;
using Overture.Desktop.Settings;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

[IntegrationTest]
[NotInParallel(DesktopTests.Key)]
public sealed class SessionListTests
{
    private long _nextId;

    [Test]
    public async Task ListFollowsNewSessionsOnlyWhileScrolledToTheNewest(CancellationToken cancellationToken)
    {
        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        try
        {
            await session.Dispatch(VerifyAsync, cancellationToken);
        }
        finally
        {
            await Task.Run(session.Dispose, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static void Settle(Window window)
    {
        for (var pass = 0; pass < 3; pass++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static bool IsAtNewest(ScrollViewer viewer)
    {
        return viewer.Offset.Y + viewer.Viewport.Height >= viewer.Extent.Height - 4;
    }

    private async Task<bool> VerifyAsync()
    {
        var logger = NullLogger.Instance;
        var settings = new SettingsStore(logger, Path.Combine(TestEnvironment.Root, "session-list", "settings.json"));
        var captures = new CaptureViewModel(new InspectionViewModel(settings, new FakeCertificateTrust(), logger));
        var list = new SessionListView { DataContext = captures };
        var window = new Window { Width = 700, Height = 420, Content = list };
        window.Show();
        try
        {
            var sessions = DesktopTests.Find<ListBox>(list, "SessionList");
            var jump = DesktopTests.Find<Button>(list, "JumpToLatestButton");
            Add(captures, 60);
            Settle(window);
            var viewer = sessions.GetVisualDescendants().OfType<ScrollViewer>().First();
            await Assert.That(viewer.Extent.Height).IsGreaterThan(viewer.Viewport.Height);
            await Assert.That(IsAtNewest(viewer)).IsTrue();
            await Assert.That(list.IsFollowing).IsTrue();
            await Assert.That(DesktopTests.Find<TextBlock>(list, "SessionSummary").Text).IsEqualTo("60 sessions");

            // Scrolled up, new sessions don't move the rows on screen; a button counts them.
            viewer.Offset = new Vector(0, 0);
            Settle(window);
            await Assert.That(list.IsFollowing).IsFalse();
            Add(captures, 3);
            Settle(window);
            await Assert.That(viewer.Offset.Y).IsEqualTo(0);
            await Assert.That(jump.IsVisible).IsTrue();
            await Assert.That(jump.Content).IsEqualTo("↓ 3 new sessions");

            // The button jumps to the newest session and follows again.
            DesktopTests.Click(list, "JumpToLatestButton");
            Settle(window);
            await Assert.That(IsAtNewest(viewer)).IsTrue();
            await Assert.That(list.IsFollowing).IsTrue();
            await Assert.That(jump.IsVisible).IsFalse();
            Add(captures, 2);
            Settle(window);
            await Assert.That(IsAtNewest(viewer)).IsTrue();

            // While the pointer moves over the rows they hold still, and catch up once it leaves.
            var rows = sessions.TranslatePoint(new Point(100, 100), window)!.Value;
            window.MouseMove(rows);
            var aimedOffset = viewer.Offset.Y;
            Add(captures, 2);
            Settle(window);
            await Assert.That(viewer.Offset.Y).IsEqualTo(aimedOffset);
            await Assert.That(list.IsFollowing).IsTrue();
            window.MouseMove(new Point(20, 20));
            Settle(window);
            await Assert.That(IsAtNewest(viewer)).IsTrue();

            // A selected session stays put while new ones arrive.
            sessions.SelectedItem = captures.Sessions[^3];
            Settle(window);
            var offset = viewer.Offset.Y;
            Add(captures, 1);
            Settle(window);
            await Assert.That(list.IsFollowing).IsFalse();
            await Assert.That(viewer.Offset.Y).IsEqualTo(offset);
            await Assert.That(jump.Content).IsEqualTo("↓ 1 new session");
            await Assert.That(ReferenceEquals(captures.SelectedSession, captures.Sessions[^4])).IsTrue();

            // Clear empties the list and follows new sessions again.
            DesktopTests.Click(list, "ClearSessionsButton");
            Settle(window);
            await Assert.That(captures.Sessions.Count).IsEqualTo(0);
            await Assert.That(jump.IsVisible).IsFalse();
            await Assert.That(list.IsFollowing).IsTrue();
        }
        finally
        {
            window.Close();
        }

        return true;
    }

    private void Add(CaptureViewModel captures, int count)
    {
        for (var index = 0; index < count; index++)
        {
            _nextId++;
            captures.Apply(new CapturedExchange
            {
                Id = _nextId,
                Kind = CaptureKind.Http,
                State = CaptureState.Completed,
                StartedAt = DateTimeOffset.UnixEpoch,
                Method = "GET",
                Url = $"http://example.test/item/{_nextId}",
                StatusCode = _nextId % 7 == 0 ? 500 : 200
            });
        }
    }
}
