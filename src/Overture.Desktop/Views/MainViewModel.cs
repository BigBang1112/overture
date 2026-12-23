using System.ComponentModel;
using System.Windows.Input;
using Overture.Desktop.About;
using Overture.Desktop.Agents;
using Overture.Desktop.Capture;
using Overture.Desktop.Inspection;
using Overture.Desktop.Proxy;
using Overture.Desktop.Rules;
using Overture.Desktop.Sharing;
using Overture.Desktop.Throttling;
using Overture.Desktop.Updates;

namespace Overture.Desktop.Views;

/// <summary>The main window's data: each workspace's and each settings section's view model, and the notice bar.</summary>
internal sealed class MainViewModel(
    CaptureViewModel captures,
    ProxyStatusViewModel proxy,
    InspectionViewModel inspection,
    RulesViewModel rules,
    ThrottlingViewModel throttling,
    CaptureHistoryViewModel history,
    SharingSettingsViewModel sharing,
    AgentSettingsViewModel agents,
    UpdatesViewModel updates) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The request list and the inspector.</summary>
    public CaptureViewModel Captures { get; } = captures;

    public ProxyStatusViewModel Proxy { get; } = proxy;

    public InspectionViewModel Inspection { get; } = inspection;

    public RulesViewModel Rules { get; } = rules;

    /// <summary>The simulated slow network, which the toolbar points out while it is on.</summary>
    public ThrottlingViewModel Throttling { get; } = throttling;

    /// <summary>Whether captures are kept when the desktop closes.</summary>
    public CaptureHistoryViewModel History { get; } = history;

    /// <summary>The extra names redaction replaces.</summary>
    public SharingSettingsViewModel Sharing { get; } = sharing;

    /// <summary>What agents may see and do.</summary>
    public AgentSettingsViewModel Agents { get; } = agents;

    /// <summary>Updates of an installed copy, in Settings and the banner when one is ready.</summary>
    public UpdatesViewModel Updates { get; } = updates;

    /// <summary>The version, links, and licenses.</summary>
    public AboutViewModel About { get; } = new();

    /// <summary>Opens the HTTPS inspection settings, from the Capture toolbar.</summary>
    public ICommand? ShowInspectionSettings { get; init; }

    public ICommand? OpenLogFolder { get; init; }

    /// <summary>What the last action did, or why it couldn't, in the bar at the bottom of the window.</summary>
    public string? Notice
    {
        get;
        set
        {
            if (!string.Equals(field, value, StringComparison.Ordinal))
            {
                field = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Notice)));
            }
        }
    }
}
