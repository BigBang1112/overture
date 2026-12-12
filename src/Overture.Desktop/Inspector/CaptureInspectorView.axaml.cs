using System.ComponentModel;
using Avalonia.Controls;

namespace Overture.Desktop.Inspector;

public sealed partial class CaptureInspectorView : UserControl
{
    private InspectorViewModel? _jsonSource;

    public CaptureInspectorView()
    {
        InitializeComponent();
        JsonLayout.DataContextChanged += (_, _) => WatchJson(JsonLayout.DataContext as InspectorViewModel);
    }

    private void WatchJson(InspectorViewModel? inspector)
    {
        if (_jsonSource is not null)
        {
            _jsonSource.PropertyChanged -= OnInspectorChanged;
        }

        _jsonSource = inspector;
        if (inspector is not null)
        {
            inspector.PropertyChanged += OnInspectorChanged;
        }

        SizeJsonRows();
    }

    private void OnInspectorChanged(object? sender, PropertyChangedEventArgs e)
    {
        SizeJsonRows();
    }

    /// <summary>
    /// Splits the JSON tab between the sides that have JSON, so a short message such as "No request body." takes only
    /// the room it needs.
    /// </summary>
    private void SizeJsonRows()
    {
        var rows = JsonLayout.RowDefinitions;
        rows[1].Height = _jsonSource?.HasRequestJson == true ? GridLength.Star : GridLength.Auto;
        rows[3].Height = _jsonSource?.HasResponseJson == true ? GridLength.Star : GridLength.Auto;
    }
}
