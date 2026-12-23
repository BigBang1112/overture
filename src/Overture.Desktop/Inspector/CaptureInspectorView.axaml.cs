using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Overture.Contracts.Captures;

namespace Overture.Desktop.Inspector;

public sealed partial class CaptureInspectorView : UserControl
{
    private readonly PaneSplit _bodySplit;
    private readonly PaneSplit _rawSplit;
    private readonly PaneSplit _hexSplit;
    private InspectorViewModel? _inspector;

    /// <summary>The tab the user last chose, shown again for the next request that has it.</summary>
    private TabItem? _chosenTab;

    /// <summary>
    /// The tab this view selected for the current request, not the user. The tab control applies a selection made
    /// while its data context changes only once the change is done, so this is how that selection is recognized.
    /// </summary>
    private TabItem? _selectingTab;

    public CaptureInspectorView()
    {
        InitializeComponent();
        _bodySplit = new PaneSplit(BodyLayout, BodySplitter, RequestBodyPane, ResponseBodyPane, SizeBodyRows);
        _rawSplit = new PaneSplit(RawLayout, RawSplitter, RequestRaw, ResponseRaw, SizeRawRows);
        _hexSplit = new PaneSplit(HexLayout, HexSplitter, RequestHexPreview, ResponseHexPreview, SizeHexRows);
        InspectorDetails.DataContextChanged += (_, _) => Watch(InspectorDetails.DataContext as InspectorViewModel);
        Inspector.SelectionChanged += OnTabChanged;
        RequestRaw.DocumentChanged += (_, _) => SizeRawRows();
        ResponseRaw.DocumentChanged += (_, _) => SizeRawRows();
        RawLayout.SizeChanged += (_, _) => SizeRawRows();
        RequestBodyPane.BodyText.DocumentChanged += (_, _) => SizeBodyRows();
        ResponseBodyPane.BodyText.DocumentChanged += (_, _) => SizeBodyRows();
        BodyLayout.SizeChanged += (_, _) => SizeBodyRows();
    }

    private void OnCopyHeader(object? sender, RoutedEventArgs e)
    {
        CopyHeader(sender, header => $"{header.Name}: {header.Value}");
    }

    private void OnCopyHeaderValue(object? sender, RoutedEventArgs e)
    {
        CopyHeader(sender, header => header.Value);
    }

    private void OnCopyQueryParameter(object? sender, RoutedEventArgs e)
    {
        CopyQueryParameter(sender, parameter => $"{parameter.Name}={parameter.Value}");
    }

    private void OnCopyQueryValue(object? sender, RoutedEventArgs e)
    {
        CopyQueryParameter(sender, parameter => parameter.Value);
    }

    private void CopyHeader(object? sender, Func<CapturedHeader, string> text)
    {
        if ((sender as MenuItem)?.DataContext is CapturedHeader header)
        {
            Copy(text(header));
        }
    }

    private void CopyQueryParameter(object? sender, Func<QueryParameter, string> text)
    {
        if ((sender as MenuItem)?.DataContext is QueryParameter parameter)
        {
            Copy(text(parameter));
        }
    }

    private void Copy(string text)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
        {
            clipboard.SetTextAsync(text).Forget(App.CurrentLogger);
        }
    }

    private void OnTabChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, Inspector))
        {
            return;
        }

        if (_selectingTab is not null && ReferenceEquals(Inspector.SelectedItem, _selectingTab))
        {
            _selectingTab = null;
            return;
        }

        _chosenTab = Inspector.SelectedItem as TabItem;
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
            ShowChosenTab(inspector);
        }

        SizeRows();
    }

    private void OnInspectorChanged(object? sender, PropertyChangedEventArgs e)
    {
        SizeRows();
    }

    /// <summary>
    /// Falls back to Overview when a capture doesn't have the chosen tab. The choice comes back on the next capture
    /// that has it.
    /// </summary>
    private void ShowChosenTab(InspectorViewModel inspector)
    {
        var tab = _chosenTab ?? InspectorOverviewTab;
        InspectorBodyTab.IsVisible = inspector.HasBodyTabs;
        InspectorHexTab.IsVisible = inspector.HasBodyTabs;
        InspectorQueryTab.IsVisible = inspector.HasQueryParameters;
        InspectorRawTab.IsVisible = !inspector.IsTunnel;
        InspectorRulesTab.IsVisible = !inspector.IsTunnel;
        if (!tab.IsVisible)
        {
            tab = InspectorOverviewTab;
        }

        if (!ReferenceEquals(Inspector.SelectedItem, tab))
        {
            _selectingTab = tab;
            Inspector.SelectedItem = tab;
        }
    }

    /// <summary>
    /// Splits the Body and Hex tabs between the sides that have something to show, so a short message such as "No
    /// body." takes only the room it needs.
    /// </summary>
    private void SizeRows()
    {
        SizeBodyRows();
        SizeHexRows();
    }

    private void SizeHexRows()
    {
        var request = _inspector?.RequestHex.HasBytes == true;
        var response = _inspector?.ResponseHex.HasBytes == true;
        if (!_hexSplit.Apply(request && response))
        {
            Split(HexLayout, 1, request, response);
        }
    }

    /// <summary>
    /// When both bodies show as text, gives the shorter the height it needs, up to half the tab, as the Raw tab does,
    /// so a short request body doesn't take half the tab from a long response. A split the user dragged comes first.
    /// </summary>
    private void SizeBodyRows()
    {
        var request = _inspector?.RequestBody;
        var response = _inspector?.ResponseBody;
        var requestFills = request?.FillsSpace == true;
        var responseFills = response?.FillsSpace == true;
        if (_bodySplit.Apply(requestFills && responseFills))
        {
            return;
        }

        Split(BodyLayout, 1, requestFills, responseFills);
        if (request?.ShowsText != true || response?.ShowsText != true)
        {
            return;
        }

        var requestShorter = RequestBodyPane.BodyText.Document.LineCount <= ResponseBodyPane.BodyText.Document.LineCount;
        var shorter = requestShorter ? RequestBodyPane : ResponseBodyPane;
        BodyLayout.RowDefinitions[requestShorter ? 1 : 3].Height = GridLength.Auto;
        shorter.MaxHeight = Math.Max(BodyLayout.Bounds.Height / 2, 80);
    }

    /// <summary>
    /// Gives the shorter of the raw request and response the height it needs, up to half the tab, and the other the
    /// rest, so a short request doesn't leave an empty box while a long response scrolls. A split the user dragged
    /// comes first.
    /// </summary>
    private void SizeRawRows()
    {
        if (_rawSplit.Apply(resizable: true))
        {
            return;
        }

        var requestShorter = RequestRaw.Document.LineCount <= ResponseRaw.Document.LineCount;
        var shorter = requestShorter ? RequestRaw : ResponseRaw;
        RawLayout.RowDefinitions[requestShorter ? 1 : 3].Height = GridLength.Auto;
        RawLayout.RowDefinitions[requestShorter ? 3 : 1].Height = GridLength.Star;
        shorter.MaxHeight = Math.Max(RawLayout.Bounds.Height / 2, 80);
    }

    /// <param name="requestRow">The request's row; the response's is two rows below.</param>
    private static void Split(Grid layout, int requestRow, bool request, bool response)
    {
        layout.RowDefinitions[requestRow].Height = request ? GridLength.Star : GridLength.Auto;
        layout.RowDefinitions[requestRow + 2].Height = response ? GridLength.Star : GridLength.Auto;
    }
}
