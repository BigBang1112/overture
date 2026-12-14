using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using Overture.Contracts.Ipc.Events;

namespace Overture.Desktop.Proxy;

/// <summary>Whether the proxy is listening and where, whether it records, and the port being edited in Settings.</summary>
internal sealed class ProxyStatusViewModel : INotifyPropertyChanged
{
    private string? _listenFailure;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string ProxyHost { get; } = IPAddress.Loopback.ToString();

    public string ProxyEndpoint => Port > 0 ? string.Create(CultureInfo.InvariantCulture, $"{ProxyHost}:{Port}") : string.Empty;

    /// <summary>The proxy's URL while it is listening; null otherwise.</summary>
    public string? ProxyAddress
    {
        get;
        private set => SetField(ref field, value);
    }

    /// <summary>The port of the proxy's built-in sample server, for Test capture.</summary>
    public int? SamplePort { get; private set; }

    /// <summary>The port the current or last proxy run was asked to listen on.</summary>
    public int Port
    {
        get;
        private set
        {
            if (SetField(ref field, value))
            {
                Notify(nameof(ProxyEndpoint));
            }
        }
    }

    /// <summary>The port being edited, applied with <see cref="ProxySession.ChangePort"/>.</summary>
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

    /// <summary>Whether the last run stopped because it couldn't listen on its port.</summary>
    public bool HasListenFailure => _listenFailure is not null;

    public bool IsRecording
    {
        get;
        private set
        {
            if (SetField(ref field, value))
            {
                Notify(nameof(RecordingText), nameof(RecordingActionText));
            }
        }
    } = true;

    public string RecordingText => IsRecording ? "Recording is on" : "Recording is paused · traffic is still forwarded";

    public string RecordingActionText => IsRecording ? "Pause recording" : "Resume recording";

    /// <summary>The toolbar's and Settings' proxy commands; set once while the window is put together.</summary>
    public ProxyCommands? Commands { get; set; }

    /// <summary>Takes in what the proxy reports about itself; other events are ignored.</summary>
    public void Apply(ProxyEvent message)
    {
        switch (message)
        {
            case ProxyListening { Port: > 0 and <= 65535, SamplePort: > 0 and <= 65535 } listening:
                SamplePort = listening.SamplePort;
                Port = listening.Port;
                ProxyAddress = new UriBuilder(Uri.UriSchemeHttp, ProxyHost, listening.Port).Uri.AbsoluteUri;
                ListeningText = "Listening";
                break;

            case RecordingChanged recording:
                IsRecording = recording.IsRecording;
                break;

            case ListenFailed failed:
                _listenFailure = $"Stopped · port {failed.Port} is unavailable";
                break;
        }
    }

    /// <summary>Shows a new proxy process starting on a port.</summary>
    public void BeginRun(int port)
    {
        _listenFailure = null;
        Port = port;
        PortText = port.ToString(CultureInfo.InvariantCulture);
        ProxyAddress = null;
        SamplePort = null;
        ListeningText = "Starting…";
    }

    /// <summary>Shows that the proxy stopped, saying why; a failure to listen explains it best.</summary>
    public void Disconnect(string status)
    {
        ProxyAddress = null;
        SamplePort = null;
        ListeningText = _listenFailure ?? status;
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
