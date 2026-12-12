using Avalonia.Controls;

namespace Overture.Desktop.Settings;

public sealed partial class LegacyWindowsProxyView : UserControl
{
    public LegacyWindowsProxyView()
    {
        InitializeComponent();
        IsVisible = OperatingSystem.IsWindows();
    }
}
