using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Overture.Contracts.Captures;
using Overture.Desktop.Capture;
using Overture.Desktop.Inspector;
using Overture.Desktop.Proxy;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

[IntegrationTest]
[NotInParallel(DesktopTests.Key)]
public sealed class SplitterTests
{
    [Test]
    public async Task SplittersStayHighlightedWhileDraggedPastTheirLimit(CancellationToken cancellationToken)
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
    public async Task TheRequestAndResponseResizeInEveryTabAndKeepTheirSplit(CancellationToken cancellationToken)
    {
        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        try
        {
            await session.Dispatch(() => VerifyInspectorAsync(cancellationToken), cancellationToken);
        }
        finally
        {
            await Task.Run(session.Dispose, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task<bool> VerifyInspectorAsync(CancellationToken cancellationToken)
    {
        var store = new CaptureStore();
        var captures = new CaptureViewModel(store, new ProxyStatusViewModel(new ProxyConnection()));
        store.Apply(Capture(1, withRequestBody: true));
        store.Apply(Capture(2, withRequestBody: true));
        store.Apply(Capture(3, withRequestBody: false));
        var view = new CaptureInspectorView { DataContext = captures };
        var window = new Window { Width = 600, Height = 800, Content = view };
        window.Show();
        try
        {
            foreach (var name in new[] { "Body", "Raw", "Hex" })
            {
                await SelectAsync(1);
                DesktopTests.Find<TabControl>(view, "Inspector").SelectedItem = DesktopTests.Find<TabItem>(view, $"Inspector{name}Tab");
                Settle(window);
                var rows = DesktopTests.Find<Grid>(view, name + "Layout").RowDefinitions;
                var splitter = DesktopTests.Find<GridSplitter>(view, name + "Splitter");
                await Assert.That(splitter.IsEffectivelyVisible).IsTrue().Because(name);
                var (request, response) = (rows[1].ActualHeight, rows[3].ActualHeight);

                // The request is short, so this also takes it past the height it would get by itself.
                var from = splitter.TranslatePoint(new Point(splitter.Bounds.Width / 2, splitter.Bounds.Height / 2), window)!.Value;
                var to = from + new Point(0, 100);
                window.MouseMove(from);
                window.MouseDown(from, MouseButton.Left);
                Settle(window);
                window.MouseMove(to, RawInputModifiers.LeftMouseButton);
                window.MouseUp(to, MouseButton.Left);
                Settle(window);
                await Assert.That(rows[1].ActualHeight).IsEqualTo(request + 100).Within(2).Because(name);
                await Assert.That(rows[3].ActualHeight).IsEqualTo(response - 100).Within(2).Because(name);

                // The split stays for the next request.
                await SelectAsync(2);
                await Assert.That(rows[1].ActualHeight).IsEqualTo(request + 100).Within(2).Because(name);

                splitter.Focus();
                window.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
                Settle(window);
                await Assert.That(rows[1].ActualHeight).IsEqualTo(request + 84).Within(2).Because(name);

                // A side with nothing to show leaves the room to the other, whatever the split.
                await SelectAsync(3);
                await Assert.That(splitter.IsVisible).IsEqualTo(name == "Raw").Because(name);
                if (name != "Raw")
                {
                    await Assert.That(rows[1].Height.IsAuto).IsTrue().Because(name);
                }

                await SelectAsync(1);
                var center = splitter.TranslatePoint(new Point(splitter.Bounds.Width / 2, splitter.Bounds.Height / 2), window)!.Value;
                for (var click = 0; click < 2; click++)
                {
                    window.MouseDown(center, MouseButton.Left);
                    window.MouseUp(center, MouseButton.Left);
                }

                Settle(window);
                await Assert.That(rows[1].ActualHeight).IsEqualTo(request).Within(2).Because(name);
            }
        }
        finally
        {
            window.Close();
        }

        return true;

        async Task SelectAsync(long id)
        {
            captures.SelectedRequest = captures.Requests.Single(item => item.Capture.Id == id);
            await captures.InspectorReady.WaitAsync(cancellationToken);
            Settle(window);
        }
    }

    private static CapturedExchange Capture(long id, bool withRequestBody)
    {
        var lines = string.Join('\n', Enumerable.Range(1, 200).Select(number => $"line {number}"));
        CapturedHeader[] headers = [new("Content-Type", "text/plain")];
        return new CapturedExchange
        {
            Id = id,
            Kind = CaptureKind.Http,
            State = CaptureState.Completed,
            StartedAt = DateTimeOffset.UnixEpoch,
            Method = "POST",
            Url = $"http://example.test/{id}",
            StatusCode = 200,
            RequestHeaders = headers,
            ResponseHeaders = headers,
            RequestBody = withRequestBody ? CapturedBodies.Write("one\ntwo"u8.ToArray(), $"split-request-{id}") : null,
            ResponseBody = CapturedBodies.Write(Encoding.UTF8.GetBytes(lines), $"split-response-{id}")
        };
    }

    private static async Task<bool> VerifyAsync()
    {
        await VerifyAsync("workspace-splitter", GridResizeDirection.Columns);
        await VerifyAsync("pane-splitter", GridResizeDirection.Rows);
        return true;
    }

    private static async Task VerifyAsync(string splitterClass, GridResizeDirection direction)
    {
        var columns = direction == GridResizeDirection.Columns;
        var splitter = new GridSplitter { ResizeDirection = direction, Classes = { splitterClass } };
        var grid = new Grid();
        if (columns)
        {
            grid.ColumnDefinitions = new ColumnDefinitions("*,12,*");
            grid.ColumnDefinitions[2].MinWidth = 200;
            Grid.SetColumn(splitter, 1);
        }
        else
        {
            grid.RowDefinitions = new RowDefinitions("*,Auto,*");
            grid.RowDefinitions[2].MinHeight = 200;
            Grid.SetRow(splitter, 1);
        }

        grid.Children.Add(splitter);
        var window = new Window { Width = 600, Height = 600, Content = grid };
        window.Show();
        try
        {
            Settle(window);
            var hover = (IBrush)window.FindResource(window.ActualThemeVariant, "CaptureHover")!;
            var center = splitter.TranslatePoint(new Point(splitter.Bounds.Width / 2, splitter.Bounds.Height / 2), window)!.Value;
            window.MouseMove(center);
            window.MouseDown(center, MouseButton.Left);
            Settle(window);
            await Assert.That(splitter.Background).IsEqualTo(hover).Because(splitterClass);

            // The far pane's minimum size stops the splitter, so the pointer ends up well past it.
            var past = columns ? new Point(580, center.Y) : new Point(center.X, 580);
            window.MouseMove(past, RawInputModifiers.LeftMouseButton);
            Settle(window);
            await Assert.That(splitter.IsPointerOver).IsFalse().Because(splitterClass);
            await Assert.That(splitter.Background).IsEqualTo(hover).Because(splitterClass);

            window.MouseUp(past, MouseButton.Left);
            Settle(window);
            await Assert.That(splitter.Background).IsNotEqualTo(hover).Because(splitterClass);
        }
        finally
        {
            window.Close();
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
}
