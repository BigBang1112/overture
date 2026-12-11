using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Overture.Contracts;

namespace Overture.Desktop.Views;

internal sealed class CaptureViewModel : INotifyPropertyChanged
{
    private const int SessionLimit = 500;
    private readonly ObservableCollection<CapturedExchange> _sessions = [];
    private long _discarded;

    public CaptureViewModel()
    {
        Sessions = new ReadOnlyObservableCollection<CapturedExchange>(_sessions);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ReadOnlyObservableCollection<CapturedExchange> Sessions
    {
        get;
    }

    public string? ProxyAddress
    {
        get;
        private set;
    }

    public bool IsEmpty => _sessions.Count == 0;

    public string Status
    {
        get;
        private set;
    } = "Starting local proxy…";

    public string? DiscardedNotice => _discarded == 0
        ? null
        : string.Create(CultureInfo.CurrentCulture, $"Captures discarded: {_discarded}");

    public void Apply(ProxyEvent message)
    {
        switch (message)
        {
            case ProxyListening { Port: > 0 and <= 65535 } listening:
                ProxyAddress = new UriBuilder(Uri.UriSchemeHttp, "127.0.0.1", listening.Port).Uri.AbsoluteUri;
                Status = "Listening · HTTP GET only";
                Notify(nameof(ProxyAddress), nameof(Status));
                break;

            case CapturedExchange capture:
                var wasEmpty = IsEmpty;
                if (_sessions.Count == SessionLimit)
                {
                    _sessions.RemoveAt(SessionLimit - 1);
                    CountDiscarded(1);
                }

                _sessions.Insert(0, capture);
                if (wasEmpty)
                {
                    Notify(nameof(IsEmpty));
                }

                break;

            case CapturesDropped dropped:
                CountDiscarded(dropped.Count);
                break;
        }
    }

    public void Disconnect(string status)
    {
        ProxyAddress = null;
        Status = status;
        Notify(nameof(ProxyAddress), nameof(Status));
    }

    private void CountDiscarded(long count)
    {
        _discarded += count;
        Notify(nameof(DiscardedNotice));
    }

    private void Notify(params ReadOnlySpan<string> properties)
    {
        foreach (var property in properties)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
        }
    }
}
