using System.ComponentModel;
using Overture.Desktop.Settings;

namespace Overture.Desktop.Capture;

/// <summary>Whether captures outlive the desktop, in Settings.</summary>
internal sealed class CaptureHistoryViewModel : INotifyPropertyChanged
{
    private readonly SettingsStore _settings;

    public CaptureHistoryViewModel(SettingsStore settings)
    {
        _settings = settings;
        settings.Changed += (_, _) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool KeepCaptures
    {
        get => _settings.Current.KeepCaptures is true;
        set
        {
            // Showing the box unchecked is not the user's choice to delete kept captures.
            if (value != KeepCaptures)
            {
                _settings.Update(current => current with { KeepCaptures = value });
            }
        }
    }

    /// <summary>What restarting to update does to the captures.</summary>
    public string RestartTip => KeepCaptures
        ? "Restart now to install. Your captures are kept."
        : "Restart now to install. This session's captures are cleared.";
}
