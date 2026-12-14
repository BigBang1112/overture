using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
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
