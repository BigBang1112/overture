using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Overture.Desktop.Inspector;

/// <summary>
/// Lets the user resize the request and response stacked in a tab. A split the user drags stays for the next
/// captures; a double-click on the splitter goes back to sizes that fit the content.
/// </summary>
internal sealed class PaneSplit
{
    private const int RequestRow = 1;
    private const int ResponseRow = 3;

    /// <summary>The least height a side keeps when the splitter is dragged.</summary>
    private const double MinPaneHeight = 56;

    private readonly Grid _layout;
    private readonly GridSplitter _splitter;
    private readonly Control _request;
    private readonly Control _response;

    /// <summary>The request's part of the height both share, or null while the content decides.</summary>
    private double? _requestShare;

    /// <param name="layout">A grid with the request in row 1, the response in row 3, and the splitter in row 2.</param>
    /// <param name="request">The request's control, whose maximum height automatic sizing may limit.</param>
    /// <param name="response">The response's control, likewise.</param>
    /// <param name="sizeToContent">Sizes the rows again after the user gives up their split.</param>
    public PaneSplit(Grid layout, GridSplitter splitter, Control request, Control response, Action sizeToContent)
    {
        _layout = layout;
        _splitter = splitter;
        _request = request;
        _response = response;

        // The splitter measures the rows as soon as it is pressed, so make them resizable before it sees the event.
        splitter.AddHandler(InputElement.PointerPressedEvent, (_, _) => FixHeights(), RoutingStrategies.Tunnel);
        splitter.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Up or Key.Down)
            {
                FixHeights();
            }
        }, RoutingStrategies.Tunnel);
        splitter.AddHandler(Thumb.DragDeltaEvent, (_, _) => Remember(), handledEventsToo: true);
        splitter.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Up or Key.Down)
            {
                Remember();
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        splitter.DoubleTapped += (_, _) =>
        {
            _requestShare = null;
            sizeToContent();
        };
    }

    /// <summary>
    /// Clears earlier sizes and applies the user's split. Returns false if there is none, so the content decides.
    /// </summary>
    /// <param name="resizable">Whether both sides have something that needs room.</param>
    public bool Apply(bool resizable)
    {
        _splitter.IsVisible = resizable;
        _request.MaxHeight = double.PositiveInfinity;
        _response.MaxHeight = double.PositiveInfinity;
        if (!resizable || _requestShare is null)
        {
            _layout.RowDefinitions[RequestRow].MinHeight = 0;
            _layout.RowDefinitions[ResponseRow].MinHeight = 0;
            return false;
        }

        SetStars(_requestShare.Value, 1 - _requestShare.Value, MinPaneHeight, MinPaneHeight);
        return true;
    }

    /// <summary>Turns the current heights into ones the splitter can change, without moving anything.</summary>
    private void FixHeights()
    {
        var request = _layout.RowDefinitions[RequestRow].ActualHeight;
        var response = _layout.RowDefinitions[ResponseRow].ActualHeight;
        if (request + response <= 0)
        {
            return;
        }

        _request.MaxHeight = double.PositiveInfinity;
        _response.MaxHeight = double.PositiveInfinity;
        SetStars(request, response, Math.Min(request, MinPaneHeight), Math.Min(response, MinPaneHeight));
    }

    private void Remember()
    {
        var request = _layout.RowDefinitions[RequestRow].Height;
        var response = _layout.RowDefinitions[ResponseRow].Height;
        if (request.IsStar && response.IsStar && request.Value + response.Value > 0)
        {
            _requestShare = request.Value / (request.Value + response.Value);
        }
    }

    private void SetStars(double request, double response, double minRequest, double minResponse)
    {
        var requestRow = _layout.RowDefinitions[RequestRow];
        var responseRow = _layout.RowDefinitions[ResponseRow];
        requestRow.Height = new GridLength(request, GridUnitType.Star);
        responseRow.Height = new GridLength(response, GridUnitType.Star);
        requestRow.MinHeight = minRequest;
        responseRow.MinHeight = minResponse;
    }
}
