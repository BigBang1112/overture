using Avalonia.Controls;

namespace Overture.Desktop.Inspector;

public sealed partial class XmlPayloadView : UserControl
{
    public XmlPayloadView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => XmlLayout.RowDefinitions[2].Height =
            DataContext is XmlBodyPreview { HasTrailingData: true } ? GridLength.Star : GridLength.Auto;
    }
}
