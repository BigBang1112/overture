using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Microsoft.Extensions.Logging.Abstractions;
using Overture.Contracts.Captures;

namespace Overture.Desktop.Inspector;

public sealed partial class CaptureInspectorView : UserControl
{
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
        InspectorDetails.DataContextChanged += (_, _) => Watch(InspectorDetails.DataContext as InspectorViewModel);
        Inspector.SelectionChanged += OnTabChanged;
    }

    private void OnCopyHeader(object? sender, RoutedEventArgs e)
    {
        CopyHeader(sender, header => $"{header.Name}: {header.Value}");
    }

    private void OnCopyHeaderValue(object? sender, RoutedEventArgs e)
    {
        CopyHeader(sender, header => header.Value);
    }

    private void CopyHeader(object? sender, Func<CapturedHeader, string> text)
    {
        if ((sender as MenuItem)?.DataContext is CapturedHeader header &&
            TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            var logger = (Application.Current as App)?.LoggerFactory.CreateLogger("Overture.Desktop") ?? NullLogger.Instance;
            clipboard.SetTextAsync(text(header)).Forget(logger);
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
    /// A tunnel has only Overview and Headers, so the other tabs hide and Overview shows in their place. The tab the
    /// user chose comes back with the next request that has it.
    /// </summary>
    private void ShowChosenTab(InspectorViewModel inspector)
    {
        TabItem[] httpOnly = [InspectorBodyTab, InspectorRawTab, InspectorRulesTab, InspectorHexTab];
        var tab = _chosenTab ?? InspectorOverviewTab;
        if (inspector.IsTunnel && httpOnly.Contains(tab))
        {
            tab = InspectorOverviewTab;
        }

        SetVisible(httpOnly, !inspector.IsTunnel);
        if (!ReferenceEquals(Inspector.SelectedItem, tab))
        {
            _selectingTab = tab;
            Inspector.SelectedItem = tab;
        }
    }

    private static void SetVisible(TabItem[] tabs, bool visible)
    {
        foreach (var tab in tabs)
        {
            tab.IsVisible = visible;
        }
    }

    /// <summary>
    /// Splits the Body and Hex tabs between the sides that have something to show, so a short message such as "No
    /// body." takes only the room it needs.
    /// </summary>
    private void SizeRows()
    {
        Split(BodyLayout, 2, _inspector?.RequestBody.FillsSpace == true, _inspector?.ResponseBody.FillsSpace == true);
        Split(HexLayout, 1, _inspector?.RequestHex.HasBytes == true, _inspector?.ResponseHex.HasBytes == true);
    }

    /// <param name="requestRow">The request's row; the response's is two rows below.</param>
    private static void Split(Grid layout, int requestRow, bool request, bool response)
    {
        layout.RowDefinitions[requestRow].Height = request ? GridLength.Star : GridLength.Auto;
        layout.RowDefinitions[requestRow + 2].Height = response ? GridLength.Star : GridLength.Auto;
    }
}
