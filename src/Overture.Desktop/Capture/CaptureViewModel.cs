using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using Overture.Contracts.Captures;
using Overture.Contracts.Ipc.Events;
using Overture.Desktop.Inspection;
using Overture.Desktop.Inspector;

namespace Overture.Desktop.Capture;

internal sealed class CaptureViewModel : INotifyPropertyChanged
{
    public const int SessionLimit = 500;
    public const long RetainedBytesLimit = 64 * 1024 * 1024;

    private readonly List<SessionViewModel> _all = [];
    private readonly Dictionary<long, SessionViewModel> _byId = [];
    private readonly ObservableCollection<SessionViewModel> _visible = [];
    private long _retainedBytes;
    private long _discarded;
    private long _idOffset;
    private long _lastId;
    private string? _listenFailure;

    public CaptureViewModel(InspectionViewModel inspection, CaptureCommands? commands = null)
    {
        Inspection = inspection;
        Commands = commands;
        Sessions = new ReadOnlyObservableCollection<SessionViewModel>(_visible);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The sessions that match the filter, newest first.</summary>
    public ReadOnlyObservableCollection<SessionViewModel> Sessions { get; }

    public string ProxyHost { get; } = IPAddress.Loopback.ToString();

    public string? ProxyAddress
    {
        get;
        private set => SetField(ref field, value);
    }

    public int? SamplePort { get; private set; }

    /// <summary>The port the current or last proxy run was asked to listen on.</summary>
    public int Port
    {
        get;
        private set => SetField(ref field, value);
    }

    /// <summary>The port being edited, applied with <c>MainWindow.ChangePort</c>.</summary>
    public string PortText
    {
        get;
        set => SetField(ref field, value ?? string.Empty);
    } = string.Empty;

    public string? PortError
    {
        get;
        set => SetField(ref field, value);
    }

    public string ListeningText
    {
        get;
        private set => SetField(ref field, value);
    } = "Starting…";

    public bool IsRecording
    {
        get;
        private set
        {
            if (SetField(ref field, value))
            {
                Notify(nameof(RecordingText), nameof(RecordingStateText), nameof(RecordingActionText));
            }
        }
    } = true;

    public string RecordingText => IsRecording ? "On" : "Paused · traffic is still forwarded";

    public string RecordingStateText => IsRecording ? "On" : "Paused";

    public string RecordingActionText => IsRecording ? "Pause" : "Resume";

    public InspectionViewModel Inspection { get; }
    public CaptureCommands? Commands { get; }

    public string? Notice
    {
        get;
        set => SetField(ref field, value);
    }

    public string FilterText
    {
        get;
        set
        {
            if (SetField(ref field, value ?? string.Empty))
            {
                Refilter();
            }
        }
    } = string.Empty;

    public SessionViewModel? SelectedSession
    {
        get;
        set
        {
            if (SetField(ref field, value))
            {
                Inspector = value is null ? null : InspectorViewModel.Create(value.Capture);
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

    public bool IsEmpty => _visible.Count == 0;

    public string EmptyText => _all.Count == 0
        ? "Set your client's HTTP proxy to the address above, or select Test capture."
        : "No captures match the filter.";

    public string? DiscardedNotice => _discarded == 0
        ? null
        : string.Create(CultureInfo.CurrentCulture, $"Captures discarded: {_discarded}");

    public void Apply(ProxyEvent message)
    {
        switch (message)
        {
            case ProxyListening { Port: > 0 and <= 65535, SamplePort: > 0 and <= 65535 } listening:
                ProxyAddress = new UriBuilder(Uri.UriSchemeHttp, ProxyHost, listening.Port).Uri.AbsoluteUri;
                SamplePort = listening.SamplePort;
                Port = listening.Port;
                ListeningText = "Listening";
                break;

            case RecordingChanged recording:
                IsRecording = recording.IsRecording;
                break;

            case ListenFailed failed:
                _listenFailure = $"Stopped · port {failed.Port} is unavailable";
                Notice = failed.Reason;
                break;

            case CapturedExchange capture:
                // Each proxy run numbers captures from the start, so earlier runs' captures keep their own ids.
                _lastId = Math.Max(_lastId, capture.Id + _idOffset);
                Upsert(capture with { Id = capture.Id + _idOffset });
                break;

            case CapturesDropped dropped:
                CountDiscarded(dropped.Count);
                break;
        }
    }

    /// <summary>Prepares for a new proxy process, keeping the captures of earlier ones.</summary>
    public void BeginRun(int port)
    {
        _idOffset = _lastId;
        if (_listenFailure is not null)
        {
            Notice = null;
            _listenFailure = null;
        }

        Port = port;
        PortText = port.ToString(CultureInfo.InvariantCulture);
        ProxyAddress = null;
        SamplePort = null;
        ListeningText = "Starting…";
    }

    public void Disconnect(string status)
    {
        ProxyAddress = null;
        SamplePort = null;
        ListeningText = _listenFailure ?? status;
    }

    private void Upsert(CapturedExchange capture)
    {
        var wasEmpty = IsEmpty;
        if (_byId.TryGetValue(capture.Id, out var existing))
        {
            var wasVisible = existing.Matches(FilterText);
            _retainedBytes -= existing.RetainedBytes;
            existing.Update(capture);
            _retainedBytes += existing.RetainedBytes;
            if (existing.Matches(FilterText) != wasVisible)
            {
                Refilter();
            }

            if (ReferenceEquals(existing, SelectedSession))
            {
                Inspector = InspectorViewModel.Create(capture);
            }
        }
        else
        {
            var session = new SessionViewModel(capture);
            _all.Insert(0, session);
            _byId.Add(capture.Id, session);
            _retainedBytes += session.RetainedBytes;
            if (session.Matches(FilterText))
            {
                _visible.Insert(0, session);
            }
        }

        Evict();
        if (wasEmpty != IsEmpty)
        {
            Notify(nameof(IsEmpty), nameof(EmptyText));
        }
    }

    private void Evict()
    {
        var evicted = 0;
        while (_all.Count > 1 && (_all.Count > SessionLimit || _retainedBytes > RetainedBytesLimit))
        {
            var oldest = _all[^1];
            _all.RemoveAt(_all.Count - 1);
            _byId.Remove(oldest.Capture.Id);
            _visible.Remove(oldest);
            _retainedBytes -= oldest.RetainedBytes;
            if (ReferenceEquals(oldest, SelectedSession))
            {
                SelectedSession = null;
            }

            evicted++;
        }

        if (evicted > 0)
        {
            CountDiscarded(evicted);
        }
    }

    private void Refilter()
    {
        var selected = SelectedSession;
        _visible.Clear();
        foreach (var session in _all)
        {
            if (session.Matches(FilterText))
            {
                _visible.Add(session);
            }
        }

        SelectedSession = selected is not null && _visible.Contains(selected) ? selected : null;
        Notify(nameof(IsEmpty), nameof(EmptyText));
    }

    private void CountDiscarded(long count)
    {
        _discarded += count;
        Notify(nameof(DiscardedNotice));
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
