using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Encodings.Web;
using System.Text.Json;
using Overture.Contracts.Agents;
using Overture.Desktop.Settings;

namespace Overture.Desktop.Agents;

/// <summary>What agents may see through the MCP helper. Changes are saved at once and apply to the next agent call.</summary>
internal sealed class AgentSettingsViewModel : INotifyPropertyChanged
{
    private readonly SettingsStore _store;

    public AgentSettingsViewModel(SettingsStore store, AgentActivityLog activity)
    {
        _store = store;
        Activity = activity.Entries;
        ((INotifyPropertyChanged)Activity).PropertyChanged += (_, _) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasActivity)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Whether agents may pause and resume recording and select requests.</summary>
    public bool AgentControl
    {
        get => _store.Current.AgentControl;
        set
        {
            if (value != AgentControl)
            {
                _store.Update(settings => settings with { AgentControl = value });
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AgentControl)));
            }
        }
    }

    /// <summary>Whether agents may read the rules script and propose changes for the user to review.</summary>
    public bool AgentRules
    {
        get => _store.Current.AgentRules;
        set
        {
            if (value != AgentRules)
            {
                _store.Update(settings => settings with { AgentRules = value });
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AgentRules)));
            }
        }
    }

    /// <summary>The latest agent requests, newest first.</summary>
    public ReadOnlyObservableCollection<AgentActivity> Activity { get; }

    public bool HasActivity => Activity.Count > 0;

    public bool HasHelper => HelperPath is not null;

    /// <summary>The command that adds Overture to Claude Code.</summary>
    public string ClaudeCodeSetup => $"claude mcp add overture -- \"{HelperPath}\" mcp";

    /// <summary>The <c>mcpServers</c> entry that most other clients, such as Claude Desktop and Cursor, read.</summary>
    public string JsonSetup => $$"""
        {
          "mcpServers": {
            "overture": {
              "command": "{{JsonEncodedText.Encode(HelperPath ?? string.Empty, JavaScriptEncoder.UnsafeRelaxedJsonEscaping)}}",
              "args": ["mcp"]
            }
          }
        }
        """;

    public bool IsNone
    {
        get => _store.Current.AgentAccess == AgentAccess.None;
        set => SetAccess(AgentAccess.None, value);
    }

    public bool IsShared
    {
        get => _store.Current.AgentAccess == AgentAccess.Shared;
        set => SetAccess(AgentAccess.Shared, value);
    }

    public bool IsAll
    {
        get => _store.Current.AgentAccess == AgentAccess.All;
        set => SetAccess(AgentAccess.All, value);
    }

    /// <summary>The detail of every capture when agents see all, as an index into the detail choices.</summary>
    public int DetailIndex
    {
        get => (int)_store.Current.AgentDetail;
        set
        {
            if (value is >= 0 and <= (int)AgentDetail.HeadersAndBodies && value != DetailIndex)
            {
                _store.Update(settings => settings with { AgentDetail = (AgentDetail)value });
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DetailIndex)));
            }
        }
    }

    /// <summary>The helper agents start, next to the app; null when this build doesn't include it.</summary>
    public string? HelperPath { get; } = FindHelper();


    /// <summary>Shows settings changed elsewhere, such as by the share dialog.</summary>
    public void Refresh()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    private static string? FindHelper()
    {
        var path = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "overture.exe" : "overture");
        return File.Exists(path) ? path : null;
    }

    private void SetAccess(AgentAccess access, bool chosen)
    {
        if (!chosen || _store.Current.AgentAccess == access)
        {
            return;
        }

        _store.Update(settings => settings with { AgentAccess = access });
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }
}
