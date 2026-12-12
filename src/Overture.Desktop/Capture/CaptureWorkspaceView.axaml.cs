using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace Overture.Desktop.Capture;

public sealed partial class CaptureWorkspaceView : UserControl
{
    public CaptureWorkspaceView()
    {
        InitializeComponent();
    }

    private void OnCompactPaneChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is TabStrip tabs && CapturePanes is { } panes)
        {
            panes.Classes.Set("inspector-active", tabs.SelectedIndex == 1);
        }
    }
}
