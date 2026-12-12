using System.ComponentModel;
using Avalonia.Controls;

namespace Overture.Desktop.Inspector;

public sealed partial class CaptureInspectorView : UserControl
{
    private InspectorViewModel? _inspector;

    public CaptureInspectorView()
    {
        InitializeComponent();
        JsonLayout.DataContextChanged += (_, _) => Watch(JsonLayout.DataContext as InspectorViewModel);
    }

    private void Watch(InspectorViewModel? inspector)
    {
        if (_inspector is not null)
        {
            _inspector.PropertyChanged -= OnInspectorChanged;
        }

        _inspector = inspector;
        if (inspector is not null)
        {
            inspector.PropertyChanged += OnInspectorChanged;
        }

        SizeRows();
    }

    private void OnInspectorChanged(object? sender, PropertyChangedEventArgs e)
    {
        SizeRows();
    }

    /// <summary>
    /// Splits the JSON and Hex tabs between the sides that have something to show, so a short message such as
    /// "No body was captured." takes only the room it needs.
    /// </summary>
    private void SizeRows()
    {
        Split(JsonLayout, _inspector?.HasRequestJson == true, _inspector?.HasResponseJson == true);
        Split(HexLayout, _inspector?.RequestHex.HasBytes == true, _inspector?.ResponseHex.HasBytes == true);
    }

    private static void Split(Grid layout, bool request, bool response)
    {
        layout.RowDefinitions[1].Height = request ? GridLength.Star : GridLength.Auto;
        layout.RowDefinitions[3].Height = response ? GridLength.Star : GridLength.Auto;
    }
}
