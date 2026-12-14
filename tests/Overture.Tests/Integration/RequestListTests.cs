using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Overture.Contracts.Captures;
using Overture.Desktop.Capture;
using Overture.Desktop.Proxy;
using Overture.Desktop.Views;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

[IntegrationTest]
[NotInParallel(DesktopTests.Key)]
public sealed class RequestListTests
{
    private readonly CaptureStore _store = new();
    private long _nextId;

    [Test]
    public async Task ListFollowsNewRequestsOnlyWhileScrolledToTheNewest(CancellationToken cancellationToken)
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

    [Test]
    public async Task ListKeepsFollowingWhenARequestArrivesDuringItsScroll(CancellationToken cancellationToken)
    {
        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        try
        {
            await session.Dispatch(VerifyScrollRaceAsync, cancellationToken);
        }
        finally
        {
            await Task.Run(session.Dispose, CancellationToken.None).ConfigureAwait(false);
        }
    }

    [Test]
    public async Task MethodColumnFitsEveryStandardMethodAndTrimsLongerOnes(CancellationToken cancellationToken)
    {
        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        try
        {
            await session.Dispatch(VerifyMethodColumnAsync, cancellationToken);
        }
        finally
        {
            await Task.Run(session.Dispose, CancellationToken.None).ConfigureAwait(false);
        }
    }

    [Test]
    public async Task SearchingHeadersAndBodiesIsRememberedForTheNextWindow(CancellationToken cancellationToken)
    {
        DesktopTests.UseFreshSettings();
        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        try
        {
            await session.Dispatch(() => VerifySearchRememberedAsync(cancellationToken), cancellationToken);
        }
        finally
        {
            await Task.Run(session.Dispose, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task<bool> VerifySearchRememberedAsync(CancellationToken cancellationToken)
    {
        var (first, firstClosed) = Open();
        var box = DesktopTests.Find<CheckBox>(first, "SearchContentBox");
        await Assert.That(box.IsChecked).IsFalse();
        box.IsChecked = true;
        await Assert.That(first.Model.Captures.SearchesHeadersAndBodies).IsTrue();
        first.Close();
        await firstClosed.WaitAsync(cancellationToken);

        var (second, secondClosed) = Open();
        await Assert.That(DesktopTests.Find<CheckBox>(second, "SearchContentBox").IsChecked).IsTrue();
        await Assert.That(second.Model.Captures.SearchesHeadersAndBodies).IsTrue();
        second.Close();
        await secondClosed.WaitAsync(cancellationToken);
        return true;

        static (MainWindow Window, Task Closed) Open()
        {
            var window = new MainWindow(DesktopTests.Data, new FakeCertificateTrust());
            var closed = new TaskCompletionSource();
            window.Closed += (_, _) => closed.TrySetResult();
            window.Show();
            Settle(window);
            return (window, closed.Task);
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
        var captures = CreateCaptures();
        var list = new RequestListView { DataContext = captures };
        var window = new Window { Width = 700, Height = 420, Content = list };
        window.Show();
        try
        {
            var listBox = DesktopTests.Find<ListBox>(list, "RequestList");
            var jump = DesktopTests.Find<Button>(list, "JumpToLatestButton");
            Add(60);
            Settle(window);
            var viewer = listBox.GetVisualDescendants().OfType<ScrollViewer>().First();
            await Assert.That(viewer.Extent.Height).IsGreaterThan(viewer.Viewport.Height);
            await Assert.That(IsAtNewest(viewer)).IsTrue();
            await Assert.That(list.IsFollowing).IsTrue();

            // Scrolled up, new requests don't move the rows on screen; a button counts them.
            viewer.Offset = new Vector(0, 0);
            Settle(window);
            await Assert.That(list.IsFollowing).IsFalse();
            Add(3);
            Settle(window);
            await Assert.That(viewer.Offset.Y).IsEqualTo(0);
            await Assert.That(jump.IsVisible).IsTrue();
            await Assert.That(jump.Content).IsEqualTo("↓ 3 new requests");

            // The button jumps to the newest request and follows again.
            DesktopTests.Click(list, "JumpToLatestButton");
            Settle(window);
            await Assert.That(IsAtNewest(viewer)).IsTrue();
            await Assert.That(list.IsFollowing).IsTrue();
            await Assert.That(jump.IsVisible).IsFalse();
            Add(2);
            Settle(window);
            await Assert.That(IsAtNewest(viewer)).IsTrue();

            // While the pointer moves over the rows they hold still, and catch up once it leaves.
            var rows = listBox.TranslatePoint(new Point(100, 100), window)!.Value;
            window.MouseMove(rows);
            var aimedOffset = viewer.Offset.Y;
            Add(2);
            Settle(window);
            await Assert.That(viewer.Offset.Y).IsEqualTo(aimedOffset);
            await Assert.That(list.IsFollowing).IsTrue();
            window.MouseMove(new Point(20, 20));
            Settle(window);
            await Assert.That(IsAtNewest(viewer)).IsTrue();

            // A selected request stays put while new ones arrive.
            listBox.SelectedItem = captures.Requests[^3];
            Settle(window);
            var offset = viewer.Offset.Y;
            Add(1);
            Settle(window);
            await Assert.That(list.IsFollowing).IsFalse();
            await Assert.That(viewer.Offset.Y).IsEqualTo(offset);
            await Assert.That(jump.Content).IsEqualTo("↓ 1 new request");
            await Assert.That(ReferenceEquals(captures.SelectedRequest, captures.Requests[^4])).IsTrue();

            // Clear empties the list and follows new requests again.
            DesktopTests.Click(list, "ClearRequestsButton");
            Settle(window);
            await Assert.That(captures.Requests.Count).IsEqualTo(0);
            await Assert.That(jump.IsVisible).IsFalse();
            await Assert.That(list.IsFollowing).IsTrue();
        }
        finally
        {
            window.Close();
        }

        return true;
    }

    private async Task<bool> VerifyScrollRaceAsync()
    {
        var captures = CreateCaptures();
        var list = new RequestListView { DataContext = captures };
        var window = new Window { Width = 700, Height = 420, Content = list };
        window.Show();
        try
        {
            var listBox = DesktopTests.Find<ListBox>(list, "RequestList");
            Add(1);
            Settle(window);
            var viewer = listBox.GetVisualDescendants().OfType<ScrollViewer>().First();

            // Rows up to the first one that doesn't fit, which is then on screen but cut off.
            while (viewer.Extent.Height <= viewer.Viewport.Height)
            {
                Add(1);
                window.UpdateLayout();
            }

            // The list's own scroll to the newest request, and another request before the layout pass that reports
            // it: the scroll then ends short of the newest request without the user moving the list.
            listBox.ScrollIntoView(listBox.ItemCount - 1);
            Add(1);
            window.UpdateLayout();
            await Assert.That(list.IsFollowing).IsTrue();

            Settle(window);
            await Assert.That(IsAtNewest(viewer)).IsTrue();
            await Assert.That(list.IsFollowing).IsTrue();
        }
        finally
        {
            window.Close();
        }

        return true;
    }

    private static async Task<bool> VerifyMethodColumnAsync()
    {
        string[] standard = ["GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS", "CONNECT", "TRACE"];
        string[] longer = ["PROPFIND", "VERYLONGCUSTOMMETHOD"];
        var store = new CaptureStore();
        var captures = new CaptureViewModel(store, new ProxyStatusViewModel(new ProxyConnection()));
        var list = new RequestListView { DataContext = captures };
        var window = new Window { Width = 700, Height = 900, Content = list };
        window.Show();
        try
        {
            var id = 0;
            foreach (var method in standard.Concat(longer))
            {
                id++;
                store.Apply(new CapturedExchange
                {
                    Id = id,
                    Kind = CaptureKind.Http,
                    State = CaptureState.InProgress,
                    StartedAt = DateTimeOffset.UnixEpoch,
                    Method = method,
                    Url = "http://example.test/"
                });
            }

            Settle(window);
            var methodCells = DesktopTests.Find<ListBox>(list, "RequestList").GetRealizedContainers()
                .Select(row => row.GetVisualDescendants().OfType<TextBlock>().First())
                .ToDictionary(cell => cell.Text!, StringComparer.Ordinal);
            foreach (var method in standard)
            {
                await Assert.That(methodCells[method].TextLayout.TextLines[0].HasCollapsed).IsFalse().Because(method);
            }

            foreach (var method in longer)
            {
                await Assert.That(methodCells[method].TextLayout.TextLines[0].HasCollapsed).IsTrue().Because(method);
                await Assert.That(ToolTip.GetTip(methodCells[method])).IsEqualTo(method);
            }
        }
        finally
        {
            window.Close();
        }

        return true;
    }

    private CaptureViewModel CreateCaptures()
    {
        return new CaptureViewModel(_store, new ProxyStatusViewModel(new ProxyConnection()));
    }

    private void Add(int count)
    {
        for (var index = 0; index < count; index++)
        {
            _nextId++;
            _store.Apply(new CapturedExchange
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
