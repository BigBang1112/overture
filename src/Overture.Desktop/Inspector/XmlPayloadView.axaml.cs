using Avalonia.Controls;

namespace Overture.Desktop.Inspector;

public sealed partial class XmlPayloadView : UserControl
{
    /// <summary>The least height a box keeps when the splitter between the XML and its trailing data is dragged.</summary>
    private const double MinBoxHeight = 48;

    public XmlPayloadView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => SizeRows();
    }

    /// <summary>
    /// Gives trailing data a third of the height under a splitter, or none at all; a drag from the last body doesn't
    /// carry over to the next.
    /// </summary>
    private void SizeRows()
    {
        var trailing = DataContext is XmlBodyPreview { HasTrailingData: true };
        var xml = XmlLayout.RowDefinitions[0];
        var rest = XmlLayout.RowDefinitions[2];
        xml.Height = new GridLength(2, GridUnitType.Star);
        xml.MinHeight = trailing ? MinBoxHeight : 0;
        rest.Height = trailing ? GridLength.Star : new GridLength(0);
        rest.MinHeight = trailing ? MinBoxHeight : 0;
    }
}
