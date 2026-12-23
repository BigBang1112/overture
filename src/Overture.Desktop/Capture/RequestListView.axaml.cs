using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Overture.Desktop.Capture;

/// <summary>
/// The request list. It follows new requests while scrolled to the newest one, and holds still otherwise: when the
/// user scrolls up or selects a request, new ones are counted on a button that jumps back to the newest.
/// </summary>
public sealed partial class RequestListView : UserControl
{
    /// <summary>
    /// The width of the Method column, taken from the header so the URLs of all rows line up and a long method
    /// doesn't widen its row's column.
    /// </summary>
    public static readonly StyledProperty<double> MethodWidthProperty =
        AvaloniaProperty.Register<RequestListView, double>(nameof(MethodWidth), double.NaN);

    /// <summary>How long after the pointer moves over the list the rows hold still, so a click lands where aimed.</summary>
    private static readonly TimeSpan AimingPause = TimeSpan.FromSeconds(1);

    private readonly DispatcherTimer _aimingTimer;
    private CaptureViewModel? _captures;
    private ScrollViewer? _viewer;
    private long? _lastPointerMove;
    private bool _scrollPending;
    private int _unseen;

    public RequestListView()
    {
        InitializeComponent();
        _aimingTimer = new DispatcherTimer { Interval = AimingPause };
        _aimingTimer.Tick += (_, _) =>
        {
            _aimingTimer.Stop();
            ScrollToLatestIfFollowing();
        };

        MethodHeader.SizeChanged += (_, e) => MethodWidth = e.NewSize.Width;
        RequestList.TemplateApplied += (_, e) =>
        {
            _viewer = e.NameScope.Find<ScrollViewer>("PART_ScrollViewer");
            if (_viewer is not null)
            {
                _viewer.ScrollChanged += OnScrollChanged;
            }
        };
        RequestList.SelectionChanged += OnSelectionChanged;
        RequestList.PointerMoved += (_, _) => _lastPointerMove = Environment.TickCount64;
        RequestList.PointerExited += (_, _) => ScrollToLatestIfFollowing();
        RequestList.DoubleTapped += (_, _) => RequestOpen();
        // The list handles Enter itself, so the handler sees it on the way down.
        RequestList.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
        FilterBox.KeyDown += OnFilterKeyDown;
        ClearRequestsButton.Click += (_, _) => ClearRequests();
        JumpToLatestButton.Click += (_, _) => FollowLatest();
    }

    public double MethodWidth
    {
        get => GetValue(MethodWidthProperty);
        private set => SetValue(MethodWidthProperty, value);
    }

    /// <summary>Raised when the user opens a request with Enter or a double click.</summary>
    public event EventHandler? OpenRequested;

    /// <summary>Whether the list scrolls to new requests as they arrive.</summary>
    internal bool IsFollowing { get; private set; } = true;

    /// <summary>New requests that arrived below the visible rows while the list was not following.</summary>
    internal int UnseenCount => _unseen;

    /// <summary>Moves focus to the filter and selects its text.</summary>
    public void FocusFilter()
    {
        FilterBox.Focus(NavigationMethod.Tab);
        FilterBox.SelectAll();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_captures is not null)
        {
            _captures.RequestAdded -= OnRequestAdded;
            _captures.PropertyChanged -= OnCapturesChanged;
        }

        _captures = DataContext as CaptureViewModel;
        if (_captures is not null)
        {
            _captures.RequestAdded += OnRequestAdded;
            _captures.PropertyChanged += OnCapturesChanged;
        }
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        _aimingTimer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnRequestAdded(object? sender, RequestViewModel request)
    {
        if (IsFollowing)
        {
            ScheduleScrollToLatest();
        }
        else
        {
            _unseen++;
            Dispatcher.UIThread.Post(UpdateJumpButton, DispatcherPriority.Background);
        }
    }

    private void OnCapturesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CaptureViewModel.SelectedRequest) && _captures?.SelectedRequest is not null)
        {
            var shown = _captures.SelectedRequest;

            // A request selected from outside the list, such as by an agent, scrolls into view.
            Dispatcher.UIThread.Post(() => RequestList.ScrollIntoView(shown), DispatcherPriority.Background);
            return;
        }

        if (e.PropertyName != nameof(CaptureViewModel.FilterText) || _captures is null)
        {
            return;
        }

        // A new filter rebuilds the list: keep the selected request in view, or else the newest when following.
        var selected = _captures.SelectedRequest;
        if (selected is not null)
        {
            Dispatcher.UIThread.Post(() => RequestList.ScrollIntoView(selected), DispatcherPriority.Background);
        }
        else if (IsFollowing)
        {
            ScheduleScrollToLatest();
        }
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_captures is not null)
        {
            _captures.SelectedRequests = RequestList.SelectedItems?.OfType<RequestViewModel>()
                .OrderBy(request => request.Capture.Id)
                .ToArray() ?? [];
        }

        // A selected request stays where it is while the user reads it; the jump button resumes following.
        if (RequestList.SelectedItem is not null && IsFollowing)
        {
            IsFollowing = false;
            UpdateJumpButton();
        }
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        // Only a change of position counts: new rows grow the list without moving it. Scrolling to the newest
        // request resumes following, and scrolling up away from it stops.
        if (e.OffsetDelta.Y == 0)
        {
            return;
        }

        var atLatest = IsAtLatest();
        if (!IsFollowing && atLatest)
        {
            IsFollowing = true;
            _unseen = 0;
        }
        else if (IsFollowing && !atLatest)
        {
            if (e.OffsetDelta.Y < 0)
            {
                IsFollowing = false;
            }
            else
            {
                // The list's own scroll, reported in the same layout pass as rows that arrived after it, so it
                // ended short of the newest request. Catch up rather than stop following.
                ScheduleScrollToLatest();
            }
        }

        UpdateJumpButton();
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && RequestList.SelectedItem is not null)
        {
            RequestOpen();
            e.Handled = true;
        }
    }

    private void OnFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !string.IsNullOrEmpty(FilterBox.Text))
        {
            FilterBox.Text = string.Empty;
            e.Handled = true;
        }
    }

    private void RequestOpen()
    {
        if (RequestList.SelectedItem is not null)
        {
            OpenRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ClearRequests()
    {
        _captures?.Clear();
        FollowLatest();
    }

    /// <summary>Scrolls to the newest request and follows new ones again.</summary>
    private void FollowLatest()
    {
        IsFollowing = true;
        _unseen = 0;
        UpdateJumpButton();
        if (RequestList.ItemCount > 0)
        {
            RequestList.ScrollIntoView(RequestList.ItemCount - 1);
        }
    }

    private void ScheduleScrollToLatest()
    {
        if (_scrollPending)
        {
            return;
        }

        // One scroll per burst of captures, after the list has laid out the new rows.
        _scrollPending = true;
        Dispatcher.UIThread.Post(
            () =>
            {
                _scrollPending = false;
                ScrollToLatestIfFollowing();
            },
            DispatcherPriority.Background);
    }

    private void ScrollToLatestIfFollowing()
    {
        if (!IsFollowing || RequestList.ItemCount == 0)
        {
            return;
        }

        // While the pointer is moving over the list, the rows hold still so a click lands on the row it was aimed at.
        if (RequestList.IsPointerOver && _lastPointerMove is not null)
        {
            var sinceMove = TimeSpan.FromMilliseconds(Environment.TickCount64 - _lastPointerMove.Value);
            if (sinceMove < AimingPause)
            {
                _aimingTimer.Stop();
                _aimingTimer.Interval = AimingPause - sinceMove;
                _aimingTimer.Start();
                return;
            }
        }

        RequestList.ScrollIntoView(RequestList.ItemCount - 1);
    }

    private bool IsAtLatest()
    {
        return _viewer is null || _viewer.Offset.Y + _viewer.Viewport.Height >= _viewer.Extent.Height - 4;
    }

    private void UpdateJumpButton()
    {
        // New requests that fit on screen were seen.
        if (IsAtLatest())
        {
            _unseen = 0;
        }

        var show = !IsFollowing && _unseen > 0;
        JumpToLatestButton.IsVisible = show;
        if (show)
        {
            var text = _unseen == 1
                ? "↓ 1 new request"
                : string.Create(CultureInfo.CurrentCulture, $"↓ {_unseen} new requests");
            JumpToLatestButton.Content = text;
            AutomationProperties.SetName(JumpToLatestButton, text.TrimStart('↓', ' '));
        }
    }
}
