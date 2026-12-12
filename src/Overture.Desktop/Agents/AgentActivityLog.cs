using System.Collections.ObjectModel;

namespace Overture.Desktop.Agents;

/// <summary>The latest agent requests, newest first, kept in memory only: never in logs.</summary>
internal sealed class AgentActivityLog
{
    public const int Capacity = 20;

    private readonly ObservableCollection<AgentActivity> _entries = [];

    public AgentActivityLog()
    {
        Entries = new ReadOnlyObservableCollection<AgentActivity>(_entries);
    }

    public ReadOnlyObservableCollection<AgentActivity> Entries { get; }

    public void Add(string text)
    {
        _entries.Insert(0, new AgentActivity(DateTimeOffset.Now, text));
        if (_entries.Count > Capacity)
        {
            _entries.RemoveAt(_entries.Count - 1);
        }
    }
}
