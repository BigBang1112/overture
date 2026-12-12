using System.Globalization;

namespace Overture.Desktop.Agents;

/// <summary>One thing an agent did, shown in Settings so the user can see what agents read and changed.</summary>
internal sealed record AgentActivity(DateTimeOffset Time, string Text)
{
    public string TimeText => Time.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture);
}
