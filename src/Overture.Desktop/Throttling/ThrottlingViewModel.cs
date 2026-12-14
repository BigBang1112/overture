using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Overture.Contracts.Agents;
using Overture.Contracts.Ipc.Commands;
using Overture.Contracts.Throttling;
using Overture.Desktop.Settings;

namespace Overture.Desktop.Throttling;

/// <summary>
/// Simulated slow networks: latency and bandwidth limits for all hosts, and other limits for listed hosts. The limits
/// are remembered, but throttling starts off each time Overture starts, so a slow network is never left on by
/// accident.
/// </summary>
internal sealed class ThrottlingViewModel : INotifyPropertyChanged
{
    private readonly SettingsStore _settings;
    private readonly ILogger _logger;
    private Func<ProxyCommand, CancellationToken, Task>? _send;
    private CancellationToken _cancellation;

    /// <param name="showSettings">Shows the throttling settings, for the toolbar's reminder that throttling is on.</param>
    public ThrottlingViewModel(SettingsStore settings, Action showSettings, ILogger logger)
    {
        _settings = settings;
        _logger = logger;
        ShowFields(settings.Current.ThrottleAllHosts, settings.Current.ThrottledHosts);
        ToggleCommand = new UiCommand(() => SetEnabled(!IsEnabled));
        ApplyCommand = new UiCommand(Apply);
        ShowSettingsCommand = new UiCommand(showSettings);
        Presets =
        [
            Preset("Slow 3G", "2,000 ms latency, 400 kbit/s down and up.", new NetworkLimits(2_000, 400, 400)),
            Preset("Fast 3G", "560 ms latency, 1,600 kbit/s down, 750 kbit/s up.", new NetworkLimits(560, 1_600, 750)),
            Preset("Stalled", "Holds each request for 5 minutes, longer than most clients wait.",
                new NetworkLimits(NetworkLimits.MaxLatencyMilliseconds, 0, 0))
        ];
        UpdateStatus();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsEnabled
    {
        get;
        private set
        {
            if (SetField(ref field, value))
            {
                Changed(nameof(ToggleText));
                UpdateStatus();
            }
        }
    }

    public string ToggleText => IsEnabled ? "Turn off" : "Turn on";

    public UiCommand ToggleCommand { get; }

    public UiCommand ApplyCommand { get; }

    public UiCommand ShowSettingsCommand { get; }

    public IReadOnlyList<ThrottlePreset> Presets { get; }

    /// <summary>Milliseconds added to each request; blank for none.</summary>
    public string LatencyText
    {
        get;
        set => SetField(ref field, value ?? string.Empty);
    } = string.Empty;

    /// <summary>Kilobits per second for all downloads together; blank for no limit.</summary>
    public string DownloadText
    {
        get;
        set => SetField(ref field, value ?? string.Empty);
    } = string.Empty;

    /// <summary>Kilobits per second for all uploads together; blank for no limit.</summary>
    public string UploadText
    {
        get;
        set => SetField(ref field, value ?? string.Empty);
    } = string.Empty;

    /// <summary>Limits for particular hosts, one per line; see <see cref="HostLimitsText"/>.</summary>
    public string HostsText
    {
        get;
        set => SetField(ref field, value ?? string.Empty);
    } = string.Empty;

    public string StatusText
    {
        get;
        private set => SetField(ref field, value);
    } = string.Empty;

    /// <summary>The result of the last change, or why it could not be made.</summary>
    public string? Message
    {
        get;
        private set => SetField(ref field, value);
    }

    public bool HasError
    {
        get;
        private set => SetField(ref field, value);
    }

    public void Connect(Func<ProxyCommand, CancellationToken, Task> send, CancellationToken cancellationToken)
    {
        _send = send;
        _cancellation = cancellationToken;
        // A new proxy starts at full speed.
        if (IsEnabled)
        {
            SendAsync().Forget(_logger);
        }
    }

    public void Disconnect()
    {
        _send = null;
    }

    /// <summary>Saves the limits in the fields and, when throttling is on, applies them.</summary>
    public void Apply()
    {
        if (!TrySave())
        {
            return;
        }

        Message = IsEnabled ? "Limits applied." : "Limits saved. Turn throttling on to use them.";
        if (IsEnabled)
        {
            SendAsync().Forget(_logger);
        }
    }

    /// <summary>Turns throttling on with the limits in the fields, or off.</summary>
    public void SetEnabled(bool enabled)
    {
        if (enabled)
        {
            if (!TrySave())
            {
                return;
            }

            if (HasNoLimits(_settings.Current))
            {
                Fail("Choose a preset or set a limit first.");
                return;
            }
        }

        IsEnabled = enabled;
        Message = null;
        SendAsync().Forget(_logger);
    }

    /// <summary>The state as agents read it.</summary>
    public AgentSlowNetwork Snapshot()
    {
        var settings = _settings.Current;
        return new AgentSlowNetwork(IsEnabled, settings.ThrottleAllHosts, settings.ThrottledHosts);
    }

    /// <summary>
    /// Makes an agent's change: new limits, if given, replace the saved ones, then throttling turns on or off. Returns
    /// why the change can't be made, in which case nothing changes.
    /// </summary>
    public string? Configure(bool on, NetworkLimits? allHosts, IReadOnlyList<HostLimits>? hosts)
    {
        var current = _settings.Current;
        var newAllHosts = allHosts ?? current.ThrottleAllHosts;
        if (!newAllHosts.IsValid)
        {
            return OutOfRange("all hosts");
        }

        var newHosts = current.ThrottledHosts;
        if (hosts is not null)
        {
            var normalized = new List<HostLimits>(hosts.Count);
            foreach (var rule in hosts)
            {
                // Agents' requests arrive as JSON, which can leave out what C# says is never null.
                if (rule?.Host is null || rule.Limits is null)
                {
                    return "Each host needs a host name.";
                }

                var host = rule.Host.Trim().TrimEnd('.').ToLowerInvariant();
                if (!HostLimitsText.IsHostPattern(host))
                {
                    return $"“{rule.Host}” is not a host name or *.domain pattern.";
                }

                if (!rule.Limits.IsValid)
                {
                    return OutOfRange(host);
                }

                normalized.Add(new HostLimits(host, rule.Limits));
            }

            newHosts = normalized;
        }

        if (on && newAllHosts.IsNone && newHosts.All(rule => rule.Limits.IsNone))
        {
            return "Set a latency or speed limit, for all hosts or for a host, to turn the slow network on.";
        }

        _settings.Update(settings => settings with { ThrottleAllHosts = newAllHosts, ThrottledHosts = newHosts });
        ShowFields(newAllHosts, newHosts);
        var wasEnabled = IsEnabled;
        IsEnabled = on;
        UpdateStatus();
        HasError = false;
        Message = (wasEnabled, on) switch
        {
            (false, true) => "An agent turned the slow network on.",
            (true, false) => "An agent turned the slow network off.",
            _ => "An agent changed the limits."
        };
        SendAsync().Forget(_logger);
        return null;
    }

    /// <summary>The command that brings the proxy in line with the saved limits and the on or off state.</summary>
    internal ConfigureThrottling CurrentCommand()
    {
        var settings = _settings.Current;
        return IsEnabled ? new ConfigureThrottling(settings.ThrottleAllHosts, settings.ThrottledHosts) : ConfigureThrottling.Off;
    }

    private static string OutOfRange(string place)
    {
        return string.Create(CultureInfo.InvariantCulture,
            $"The limits for {place} are out of range: latency can be 0 to {NetworkLimits.MaxLatencyMilliseconds:N0} ms, and speeds 0 to {NetworkLimits.MaxKbps:N0} kbit/s.");
    }

    private static bool HasNoLimits(DesktopSettings settings)
    {
        return settings.ThrottleAllHosts.IsNone && settings.ThrottledHosts.All(rule => rule.Limits.IsNone);
    }

    private static string FormatLimit(int value)
    {
        return value == 0 ? string.Empty : value.ToString(CultureInfo.InvariantCulture);
    }

    private ThrottlePreset Preset(string name, string description, NetworkLimits limits)
    {
        return new ThrottlePreset(name, description, new UiCommand(() =>
        {
            LatencyText = FormatLimit(limits.LatencyMilliseconds);
            DownloadText = FormatLimit(limits.DownloadKbps);
            UploadText = FormatLimit(limits.UploadKbps);
            SetEnabled(true);
            if (IsEnabled)
            {
                Message = $"{name} applied to all hosts.";
            }
        }));
    }

    /// <summary>Reads and saves the fields, or explains the first one that can't be read.</summary>
    private bool TrySave()
    {
        if (!HostLimitsText.TryParseLimit(LatencyText, NetworkLimits.MaxLatencyMilliseconds, out var latency))
        {
            return Fail(HostLimitsText.LatencyError("Latency"));
        }

        if (!HostLimitsText.TryParseLimit(DownloadText, NetworkLimits.MaxKbps, out var download))
        {
            return Fail(HostLimitsText.SpeedError("Download"));
        }

        if (!HostLimitsText.TryParseLimit(UploadText, NetworkLimits.MaxKbps, out var upload))
        {
            return Fail(HostLimitsText.SpeedError("Upload"));
        }

        if (HostLimitsText.Parse(HostsText, out var error) is not { } hosts)
        {
            return Fail(error!);
        }

        var allHosts = new NetworkLimits(latency, download, upload);
        _settings.Update(settings => settings with { ThrottleAllHosts = allHosts, ThrottledHosts = hosts });
        ShowFields(allHosts, hosts);
        HasError = false;
        UpdateStatus();
        return true;
    }

    private bool Fail(string message)
    {
        Message = message;
        HasError = true;
        return false;
    }

    private void ShowFields(NetworkLimits allHosts, IReadOnlyList<HostLimits> hosts)
    {
        LatencyText = FormatLimit(allHosts.LatencyMilliseconds);
        DownloadText = FormatLimit(allHosts.DownloadKbps);
        UploadText = FormatLimit(allHosts.UploadKbps);
        HostsText = HostLimitsText.Format(hosts);
    }

    private void UpdateStatus()
    {
        if (!IsEnabled)
        {
            StatusText = "Off. Traffic goes through at full speed.";
            return;
        }

        var settings = _settings.Current;
        var hosts = settings.ThrottledHosts.Count switch
        {
            0 => string.Empty,
            1 => "; 1 host has its own limits",
            var count => $"; {count} hosts have their own limits"
        };
        StatusText = settings.ThrottleAllHosts.IsNone
            ? $"On. All hosts: full speed{hosts}."
            : $"On. All hosts: {settings.ThrottleAllHosts.Describe()}{hosts}.";
    }

    private async Task SendAsync()
    {
        if (_send is not { } send)
        {
            return;
        }

        try
        {
            await send(CurrentCommand(), _cancellation);
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // The proxy stopped; Connect sends the limits again to the next one.
        }
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string property = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        Changed(property);
        return true;
    }

    private void Changed(string property)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
}
