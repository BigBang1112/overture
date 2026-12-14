using Avalonia;
using Avalonia.Controls;

namespace Overture.Desktop.Settings;

public sealed partial class ProxySettingsView : UserControl
{
    public ProxySettingsView()
    {
        InitializeComponent();
    }

    internal void ScrollToInspection()
    {
        SettingsScrollViewer.Offset = new Vector(0, InspectionSection.Bounds.Top);
    }

    internal void ScrollToThrottling()
    {
        SettingsScrollViewer.Offset = new Vector(0, ThrottlingSection.Bounds.Top);
    }
}
