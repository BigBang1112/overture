using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;

namespace Overture.Desktop.Capture;

public sealed partial class CaptureWorkspaceView : UserControl
{
    private readonly double _listMinWidth;
    private readonly double _inspectorMinWidth;

    public CaptureWorkspaceView()
    {
        InitializeComponent();
        _listMinWidth = CapturePanes.ColumnDefinitions[0].MinWidth;
        _inspectorMinWidth = CapturePanes.ColumnDefinitions[2].MinWidth;
        CompactPaneSelector.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty)
            {
                FitPanes();
            }
        };
    }

    /// <summary>
    /// The minimum widths keep both panes usable side by side. In a narrow window one pane spans all the columns, and
    /// the minimums would add up to more than the window has.
    /// </summary>
    private void FitPanes()
    {
        var compact = CompactPaneSelector.IsVisible;
        CapturePanes.ColumnDefinitions[0].MinWidth = compact ? 0 : _listMinWidth;
        CapturePanes.ColumnDefinitions[2].MinWidth = compact ? 0 : _inspectorMinWidth;
    }

    /// <summary>Moves focus to the request filter.</summary>
    public void FocusFilter()
    {
        if (CompactPaneSelector.IsVisible && CompactPaneSelector.SelectedIndex != 0)
        {
            // The list shows after the next layout; a hidden filter can't take focus.
            CompactPaneSelector.SelectedIndex = 0;
            Dispatcher.UIThread.Post(RequestListPane.FocusFilter, DispatcherPriority.Loaded);
            return;
        }

        RequestListPane.FocusFilter();
    }

    /// <summary>In a narrow window, opening a request shows the inspector in place of the list.</summary>
    private void OnListOpenRequested(object? sender, EventArgs e)
    {
        if (CompactPaneSelector.IsVisible)
        {
            CompactPaneSelector.SelectedIndex = 1;
        }
    }

    private void OnCompactPaneChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is TabStrip tabs && CapturePanes is not null)
        {
            CapturePanes.Classes.Set("inspector-active", tabs.SelectedIndex == 1);
        }
    }
}
