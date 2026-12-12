using System.ComponentModel;
using Overture.Contracts.Agents;
using Overture.Desktop.Settings;

namespace Overture.Desktop.Agents;

/// <summary>What agents may see through the MCP helper. Changes are saved at once and apply to the next agent call.</summary>
internal sealed class AgentSettingsViewModel(SettingsStore store) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsNone
    {
        get => store.Current.AgentAccess == AgentAccess.None;
        set => SetAccess(AgentAccess.None, value);
    }

    public bool IsShared
    {
        get => store.Current.AgentAccess == AgentAccess.Shared;
        set => SetAccess(AgentAccess.Shared, value);
    }

    public bool IsAll
    {
        get => store.Current.AgentAccess == AgentAccess.All;
        set => SetAccess(AgentAccess.All, value);
    }

    /// <summary>The detail of every capture when agents see all, as an index into the detail choices.</summary>
    public int DetailIndex
    {
        get => (int)store.Current.AgentDetail;
        set
        {
            if (value is >= 0 and <= (int)AgentDetail.HeadersAndBodies && value != DetailIndex)
            {
                store.Update(settings => settings with { AgentDetail = (AgentDetail)value });
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DetailIndex)));
            }
        }
    }

    /// <summary>The helper agents start, next to the app; null when this build doesn't include it.</summary>
    public string? HelperPath { get; } = FindHelper();

    public string HelperText => HelperPath is { } path
        ? $"Agents connect by running \"{path}\" mcp as an MCP server."
        : "This build doesn't include the overture helper that agents connect with.";

    private static string? FindHelper()
    {
        var path = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "overture.exe" : "overture");
        return File.Exists(path) ? path : null;
    }

    private void SetAccess(AgentAccess access, bool chosen)
    {
        if (!chosen || store.Current.AgentAccess == access)
        {
            return;
        }

        store.Update(settings => settings with { AgentAccess = access });
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }
}
