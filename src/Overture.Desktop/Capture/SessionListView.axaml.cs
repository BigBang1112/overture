using System.ComponentModel;
using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Overture.Desktop.Capture;

/// <summary>
/// The session list. It follows new sessions while scrolled to the newest one, and holds still otherwise: when the
/// user scrolls up or selects a session, new ones are counted on a button that jumps back to the newest.
/// </summary>
public sealed partial class SessionListView : UserControl
{
    /// <summary>How long after the pointer moves over the list the rows hold still, so a click lands where aimed.</summary>
    private static readonly TimeSpan AimingPause = TimeSpan.FromSeconds(1);

    private readonly DispatcherTimer _aimingTimer;
    private CaptureViewModel? _captures;
    private ScrollViewer? _viewer;
    private long? _lastPointerMove;
    private bool _scrollPending;
    private int _unseen;

    public SessionListView()
    {
        InitializeComponent();
        _aimingTimer = new DispatcherTimer { Interval = AimingPause };
        _aimingTimer.Tick += (_, _) =>
        {
            _aimingTimer.Stop();
            ScrollToLatestIfFollowing();
        };

        SessionList.TemplateApplied += (_, e) =>
        {
            _viewer = e.NameScope.Find<ScrollViewer>("PART_ScrollViewer");
            if (_viewer is not null)
            {
                _viewer.ScrollChanged += OnScrollChanged;
            }
        };
        SessionList.SelectionChanged += OnSelectionChanged;
        SessionList.PointerMoved += (_, _) => _lastPointerMove = Environment.TickCount64;
        SessionList.PointerExited += (_, _) => ScrollToLatestIfFollowing();
        SessionList.DoubleTapped += (_, _) => RequestOpen();
        // The list handles Enter itself, so the handler sees it on the way down.
        SessionList.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
        FilterBox.KeyDown += OnFilterKeyDown;
        ClearSessionsButton.Click += (_, _) => ClearSessions();
        JumpToLatestButton.Click += (_, _) => FollowLatest();
    }

    /// <summary>Raised when the user opens a session with Enter or a double click.</summary>
    public event EventHandler? OpenRequested;

    /// <summary>Whether the list scrolls to new sessions as they arrive.</summary>
    internal bool IsFollowing { get; private set; } = true;

    /// <summary>New sessions that arrived below the visible rows while the list was not following.</summary>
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
            _captures.SessionAdded -= OnSessionAdded;
            _captures.PropertyChanged -= OnCapturesChanged;
        }

        _captures = DataContext as CaptureViewModel;
        if (_captures is not null)
        {
            _captures.SessionAdded += OnSessionAdded;
            _captures.PropertyChanged += OnCapturesChanged;
        }
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        _aimingTimer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnSessionAdded(object? sender, SessionViewModel session)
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
        if (e.PropertyName != nameof(CaptureViewModel.FilterText) || _captures is null)
        {
            return;
        }

        // A new filter rebuilds the list: keep the selected session in view, or else the newest when following.
        if (_captures.SelectedSession is { } selected)
        {
            Dispatcher.UIThread.Post(() => SessionList.ScrollIntoView(selected), DispatcherPriority.Background);
        }
        else if (IsFollowing)
        {
            ScheduleScrollToLatest();
        }
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        // A selected session stays where it is while the user reads it; the jump button resumes following.
        if (SessionList.SelectedItem is not null && IsFollowing)
        {
            IsFollowing = false;
            UpdateJumpButton();
        }
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        // Only a change of position counts: new rows grow the list without moving it. Scrolling to the newest
        // session resumes following, and scrolling away from it stops.
        if (e.OffsetDelta.Y == 0)
        {
            return;
        }

        var atLatest = IsAtLatest();
        if (atLatest != IsFollowing)
        {
            IsFollowing = atLatest;
            if (atLatest)
            {
                _unseen = 0;
            }
        }

        UpdateJumpButton();
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && SessionList.SelectedItem is not null)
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
        if (SessionList.SelectedItem is not null)
        {
            OpenRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ClearSessions()
    {
        _captures?.Clear();
        FollowLatest();
    }

    /// <summary>Scrolls to the newest session and follows new ones again.</summary>
    private void FollowLatest()
    {
        IsFollowing = true;
        _unseen = 0;
        UpdateJumpButton();
        if (SessionList.ItemCount > 0)
        {
            SessionList.ScrollIntoView(SessionList.ItemCount - 1);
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
        if (!IsFollowing || SessionList.ItemCount == 0)
        {
            return;
        }

        // While the pointer is moving over the list, the rows hold still so a click lands on the row it was aimed at.
        if (SessionList.IsPointerOver && _lastPointerMove is { } moved)
        {
            var sinceMove = TimeSpan.FromMilliseconds(Environment.TickCount64 - moved);
            if (sinceMove < AimingPause)
            {
                _aimingTimer.Stop();
                _aimingTimer.Interval = AimingPause - sinceMove;
                _aimingTimer.Start();
                return;
            }
        }

        SessionList.ScrollIntoView(SessionList.ItemCount - 1);
    }

    private bool IsAtLatest()
    {
        return _viewer is null || _viewer.Offset.Y + _viewer.Viewport.Height >= _viewer.Extent.Height - 4;
    }

    private void UpdateJumpButton()
    {
        // New sessions that fit on screen were seen.
        if (IsAtLatest())
        {
            _unseen = 0;
        }

        var show = !IsFollowing && _unseen > 0;
        JumpToLatestButton.IsVisible = show;
        if (show)
        {
            var text = _unseen == 1
                ? "↓ 1 new session"
                : string.Create(CultureInfo.CurrentCulture, $"↓ {_unseen} new sessions");
            JumpToLatestButton.Content = text;
            AutomationProperties.SetName(JumpToLatestButton, text.TrimStart('↓', ' '));
        }
    }
}
