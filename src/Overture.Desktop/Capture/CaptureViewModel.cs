using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging.Abstractions;
using Overture.Contracts.Captures;
using Overture.Desktop.Inspector;
using Overture.Desktop.Proxy;

namespace Overture.Desktop.Capture;

/// <summary>
/// The request list and the inspector: the captures in <see cref="CaptureStore"/> that match the filter, the selected
/// ones, and the inspector for the one in focus.
/// </summary>
internal sealed class CaptureViewModel : INotifyPropertyChanged
{
    private readonly CaptureStore _store;
    private readonly ProxyStatusViewModel _proxy;
    private readonly List<RequestViewModel> _all = [];
    private readonly Dictionary<long, RequestViewModel> _byId = [];
    private readonly RequestCollection _visible = [];
    private readonly HashSet<long> _bodyMatches = [];
    private readonly ILogger _logger;
    private long? _awaitedResend;
    private CancellationTokenSource? _inspectorLoading;
    private CancellationTokenSource? _bodySearch;

    /// <param name="proxy">Whether the proxy is listening, which the empty list explains.</param>
    public CaptureViewModel(CaptureStore store, ProxyStatusViewModel proxy, ILogger? logger = null)
    {
        _store = store;
        _proxy = proxy;
        _logger = logger ?? NullLogger.Instance;
        Requests = new ReadOnlyObservableCollection<RequestViewModel>(_visible);
        foreach (var capture in store.Captures)
        {
            OnAdded(capture);
        }

        store.Restored += (_, _) => OnRestored();
        store.Added += (_, capture) => OnAdded(capture);
        store.Updated += (_, capture) => OnUpdated(capture);
        store.Cleared += (_, _) => OnCleared();
        store.SharingChanged += (_, ids) => OnSharingChanged(ids);
        store.DroppedChanged += (_, _) => Notify(nameof(SummaryText), nameof(SummaryTip));
        proxy.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ProxyStatusViewModel.ProxyAddress))
            {
                Notify(nameof(EmptyText));
            }
        };
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised when a new capture joins <see cref="Requests"/>, so the list can follow or count it.</summary>
    public event EventHandler<RequestViewModel>? RequestAdded;

    /// <summary>The requests that match the filter, oldest first, so new captures never move the rows above them.</summary>
    public ReadOnlyObservableCollection<RequestViewModel> Requests { get; }

    /// <summary>The commands for the selected requests; set once while the window is put together.</summary>
    public CaptureCommands? Commands { get; set; }

    /// <summary>How long typing pauses before a body search starts reading files.</summary>
    public static readonly TimeSpan BodySearchDelay = TimeSpan.FromMilliseconds(250);

    public string FilterText
    {
        get;
        set
        {
            if (SetField(ref field, value ?? string.Empty))
            {
                Notify(nameof(SearchHighlight));
                Refilter();
            }
        }
    } = string.Empty;

    /// <summary>The filter text the inspector marks, or null for a filter that only looks at processes.</summary>
    public string? SearchHighlight =>
        RequestViewModel.SearchesContent(FilterText) && !string.IsNullOrWhiteSpace(FilterText) ? FilterText : null;

    /// <summary>
    /// Whether the filter also matches header fields, at once, and bodies, which a background search reads from disk
    /// and adds to the list as it finds them.
    /// </summary>
    public bool SearchesHeadersAndBodies
    {
        get;
        set
        {
            if (SetField(ref field, value))
            {
                Refilter();
            }
        }
    }

    /// <summary>Whether a body search is reading files for the current filter.</summary>
    public bool IsSearchingBodies
    {
        get;
        private set
        {
            if (SetField(ref field, value))
            {
                Notify(nameof(SummaryText), nameof(EmptyText));
            }
        }
    }

    /// <summary>The body search for the current filter; completes when it has looked at every finished request.</summary>
    public Task BodySearch { get; private set; } = Task.CompletedTask;

    public RequestViewModel? SelectedRequest
    {
        get;
        set
        {
            if (SetField(ref field, value))
            {
                ShowInspector(value?.Capture);
            }
        }
    }

    public InspectorViewModel? Inspector
    {
        get;
        private set
        {
            if (SetField(ref field, value))
            {
                Notify(nameof(HasInspector));
            }
        }
    }

    public bool HasInspector => Inspector is not null;

    /// <summary>
    /// Completes once <see cref="Inspector"/> shows the latest snapshot of the selected capture with its bodies read;
    /// canceled if a later snapshot or selection takes over first.
    /// </summary>
    public Task InspectorReady { get; private set; } = Task.CompletedTask;

    public bool IsEmpty => _visible.Count == 0;

    public string EmptyText => (_all.Count, _proxy.ProxyAddress) switch
    {
        (0, null) => "Captured requests will appear here.",
        (0, _) => "Set your client's HTTP proxy to the address above to start capturing.",
        _ when IsSearchingBodies => "Searching bodies…",
        _ => "No requests match the filter."
    };

    public bool HasRequests => _all.Count > 0;

    /// <summary>How many requests are listed, and how much body data they hold on disk.</summary>
    public string SummaryText
    {
        get
        {
            var count = FilterText.Length == 0
                ? string.Create(CultureInfo.CurrentCulture, $"{_all.Count} {(_all.Count == 1 ? "request" : "requests")}")
                : string.Create(CultureInfo.CurrentCulture, $"{_visible.Count} of {_all.Count} requests");
            if (_store.BodyBytes > 0)
            {
                count += $" · {BodyFormatter.FormatSize(_store.BodyBytes)} of bodies";
            }

            if (IsSearchingBodies)
            {
                count += " · searching bodies…";
            }

            return _store.Dropped == 0
                ? count
                : string.Create(CultureInfo.CurrentCulture, $"{count} · {_store.Dropped} dropped");
        }
    }

    public string SummaryTip =>
        $"Overture keeps every request and its complete bodies until you clear the list{(OutlivesApp ? "" : " or close the app")}. " +
        (_store.Dropped == 0
            ? "Bodies are kept on disk, not in memory."
            : "Dropped requests arrived while the app had stopped reading from the proxy.");

    /// <summary>Whether the captures are kept when the app closes.</summary>
    public bool OutlivesApp
    {
        get;
        set
        {
            if (SetField(ref field, value))
            {
                Notify(nameof(SummaryTip));
            }
        }
    }

    /// <summary>
    /// The selected requests, oldest first, for actions on several at once; <see cref="SelectedRequest"/> is the one
    /// the inspector shows. The request list keeps it up to date.
    /// </summary>
    public IReadOnlyList<RequestViewModel> SelectedRequests
    {
        get;
        set
        {
            field = value;
            Notify(nameof(SelectedRequests), nameof(SelectionIsShared));
        }
    } = [];

    /// <summary>Whether any selected request is shared with agents, so it can stop being shared.</summary>
    public bool SelectionIsShared => SelectedRequests.Any(request => request.IsShared);

    /// <summary>Selects a request in the list, clearing the filter when it hides the request.</summary>
    public bool Show(long id)
    {
        if (!_byId.TryGetValue(id, out var request))
        {
            return false;
        }

        if (!IsVisible(request))
        {
            FilterText = string.Empty;
        }

        SelectedRequest = request;
        return true;
    }

    /// <summary>Selects the capture of a request sent with this resend id when it arrives.</summary>
    public void SelectWhenResent(long resendId)
    {
        _awaitedResend = resendId;
    }

    /// <summary>Removes every request, from the list and from the store.</summary>
    public void Clear()
    {
        _store.Clear();
    }

    private void OnAdded(CapturedExchange capture)
    {
        var request = new RequestViewModel(capture);
        var shared = _store.SharedDetail(capture.Id);
        if (shared is not null)
        {
            request.SetShared(shared.Value);
        }

        _all.Insert(PositionOf(_all, request), request);
        _byId.Add(capture.Id, request);
        if (IsVisible(request))
        {
            _visible.Insert(PositionOf(_visible, request), request);
            RequestAdded?.Invoke(this, request);
        }
        else
        {
            SearchFinished(request);
        }

        NotifyCounts();
        SelectIfResent(capture);
    }

    private void OnRestored()
    {
        foreach (var capture in _store.Captures)
        {
            var request = new RequestViewModel(capture);
            _all.Add(request);
            _byId.Add(capture.Id, request);
        }

        Refilter();
        if (_visible.Count > 0)
        {
            // The list scrolls to the newest one.
            RequestAdded?.Invoke(this, _visible[^1]);
        }
    }

    private void OnUpdated(CapturedExchange capture)
    {
        if (!_byId.TryGetValue(capture.Id, out var existing))
        {
            return;
        }

        var wasVisible = IsVisible(existing);
        var wasFinished = existing.Capture.State != CaptureState.InProgress;
        existing.Update(capture);

        // Only this row joins or leaves the list, so the rest keep their place on screen.
        var isVisible = IsVisible(existing);
        if (isVisible && !wasVisible)
        {
            _visible.Insert(PositionOf(_visible, existing), existing);
        }
        else if (!isVisible && wasVisible)
        {
            _visible.Remove(existing);
            if (ReferenceEquals(existing, SelectedRequest))
            {
                SelectedRequest = null;
            }
        }

        if (ReferenceEquals(existing, SelectedRequest))
        {
            ShowInspector(capture);
        }

        if (!wasFinished)
        {
            SearchFinished(existing);
        }

        NotifyCounts();
        SelectIfResent(capture);
    }

    private void OnCleared()
    {
        SelectedRequest = null;
        _all.Clear();
        _byId.Clear();
        StopBodySearch();
        _visible.ReplaceAll([]);
        NotifyCounts();
    }

    private void OnSharingChanged(IReadOnlyList<long> ids)
    {
        foreach (var id in ids)
        {
            if (_byId.TryGetValue(id, out var request))
            {
                request.SetShared(_store.SharedDetail(id));
            }
        }

        Notify(nameof(SelectionIsShared));
    }

    private void SelectIfResent(CapturedExchange capture)
    {
        if (capture.ResendId is not null && capture.ResendId.Value == _awaitedResend)
        {
            _awaitedResend = null;
            Show(capture.Id);
        }
    }

    /// <summary>Where a request goes to keep the list in capture order; almost always the end.</summary>
    private static int PositionOf(IList<RequestViewModel> requests, RequestViewModel request)
    {
        var index = requests.Count;
        while (index > 0 && requests[index - 1].Capture.Id > request.Capture.Id)
        {
            index--;
        }

        return index;
    }

    private bool IsVisible(RequestViewModel request)
    {
        return request.Matches(FilterText, SearchesHeadersAndBodies) || _bodyMatches.Contains(request.Capture.Id);
    }

    private void Refilter()
    {
        var selected = SelectedRequest;
        StopBodySearch();
        _visible.ReplaceAll(_all.Where(IsVisible));
        SelectedRequest = selected is not null && IsVisible(selected) ? selected : null;
        NotifyCounts();
        if (SearchesHeadersAndBodies && RequestViewModel.SearchesContent(FilterText))
        {
            _bodySearch = new CancellationTokenSource();
            // Newest first: what the user is looking for is most often recent.
            var candidates = _all
                .Where(request => !IsVisible(request) && request.Capture.State != CaptureState.InProgress)
                .Reverse()
                .ToArray();
            BodySearch = SearchBodiesAsync(candidates, FilterText, _bodySearch.Token);
            BodySearch.Forget(_logger);
        }
    }

    private void StopBodySearch()
    {
        _bodySearch?.Cancel();
        _bodySearch?.Dispose();
        _bodySearch = null;
        _bodyMatches.Clear();
        IsSearchingBodies = false;
        BodySearch = Task.CompletedTask;
    }

    /// <summary>Searches the bodies of requests the filter doesn't match otherwise, and lists those that match.</summary>
    private async Task SearchBodiesAsync(RequestViewModel[] candidates, string filter, CancellationToken cancellationToken)
    {
        if (candidates.Length == 0)
        {
            return;
        }

        IsSearchingBodies = true;
        try
        {
            await Task.Delay(BodySearchDelay, cancellationToken);
            foreach (var request in candidates)
            {
                await SearchAsync(request, filter, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            // A canceled search was replaced, and the next one says whether it is searching.
            if (!cancellationToken.IsCancellationRequested)
            {
                IsSearchingBodies = false;
            }
        }
    }

    /// <summary>Searches a request that just finished, while the filter searches bodies and doesn't match it otherwise.</summary>
    private void SearchFinished(RequestViewModel request)
    {
        var search = _bodySearch;
        if (search is not null && request.Capture.State != CaptureState.InProgress && !IsVisible(request))
        {
            SearchOneAsync(request, FilterText, search.Token).Forget(_logger);
        }
    }

    private async Task SearchOneAsync(RequestViewModel request, string filter, CancellationToken cancellationToken)
    {
        try
        {
            await SearchAsync(request, filter, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task SearchAsync(RequestViewModel request, string filter, CancellationToken cancellationToken)
    {
        var capture = request.Capture;
        var found = await Task.Run(() => Capture.BodySearch.ContainsAsync(capture, filter, cancellationToken), cancellationToken);
        if (!found || cancellationToken.IsCancellationRequested ||
            !_byId.TryGetValue(capture.Id, out var listed) || !ReferenceEquals(listed, request))
        {
            return;
        }

        _bodyMatches.Add(capture.Id);
        if (!_visible.Contains(request))
        {
            _visible.Insert(PositionOf(_visible, request), request);
            NotifyCounts();
        }
    }

    /// <summary>Shows a snapshot in the inspector and loads its bodies from disk in the background.</summary>
    private void ShowInspector(CapturedExchange? capture)
    {
        _inspectorLoading?.Cancel();
        _inspectorLoading?.Dispose();
        _inspectorLoading = null;
        if (capture is null)
        {
            Inspector = null;
            return;
        }

        var inspector = InspectorViewModel.Create(capture, _logger);
        _inspectorLoading = new CancellationTokenSource();
        if (Inspector?.CaptureId == capture.Id)
        {
            InspectorReady = ShowWhenReadAsync(inspector, _inspectorLoading.Token);
        }
        else
        {
            Inspector = inspector;
            InspectorReady = inspector.StartLoading(_inspectorLoading.Token);
        }

        InspectorReady.Forget(_logger);
    }

    /// <summary>
    /// Shows a newer snapshot of the capture on show once its bodies are read, or once reading takes long enough for the
    /// inspector to say it is loading. Snapshots keep arriving while a response downloads, and replacing the inspector
    /// at once would blank the bodies on each one until they are read again.
    /// </summary>
    private async Task ShowWhenReadAsync(InspectorViewModel inspector, CancellationToken cancellationToken)
    {
        var loading = inspector.StartLoading(cancellationToken);
        if (!loading.IsCompleted)
        {
            await Task.WhenAny(loading, Task.Delay(InspectorViewModel.LoadingDelay, cancellationToken));
            cancellationToken.ThrowIfCancellationRequested();
        }

        Inspector = inspector;
        await loading;
    }

    private void NotifyCounts()
    {
        Notify(nameof(IsEmpty), nameof(EmptyText), nameof(HasRequests), nameof(SummaryText));
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string property = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        Notify(property);
        return true;
    }

    private void Notify(params ReadOnlySpan<string> properties)
    {
        foreach (var property in properties)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
        }
    }
}
