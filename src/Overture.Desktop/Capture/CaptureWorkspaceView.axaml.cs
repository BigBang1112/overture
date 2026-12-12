using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;

namespace Overture.Desktop.Capture;

public sealed partial class CaptureWorkspaceView : UserControl
{
    public CaptureWorkspaceView()
    {
        InitializeComponent();
    }

    /// <summary>Moves focus to the session filter.</summary>
    public void FocusFilter()
    {
        if (CompactPaneSelector.IsVisible && CompactPaneSelector.SelectedIndex != 0)
        {
            // The list shows after the next layout; a hidden filter can't take focus.
            CompactPaneSelector.SelectedIndex = 0;
            Dispatcher.UIThread.Post(SessionListPane.FocusFilter, DispatcherPriority.Loaded);
            return;
        }

        SessionListPane.FocusFilter();
    }

    /// <summary>In a narrow window, opening a session shows the inspector in place of the list.</summary>
    private void OnSessionOpenRequested(object? sender, EventArgs e)
    {
        if (CompactPaneSelector.IsVisible)
        {
            CompactPaneSelector.SelectedIndex = 1;
        }
    }

    private void OnCompactPaneChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is TabStrip tabs && CapturePanes is { } panes)
        {
            panes.Classes.Set("inspector-active", tabs.SelectedIndex == 1);
        }
    }
}
