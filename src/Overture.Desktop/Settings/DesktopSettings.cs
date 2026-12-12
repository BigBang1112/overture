namespace Overture.Desktop.Settings;

/// <summary>Choices the desktop remembers between runs.</summary>
internal sealed record DesktopSettings
{
    public bool InspectionEnabled { get; init; }

    public IReadOnlyList<string> ExcludedHosts { get; init; } = [];

    /// <summary>Whether the user chose not to set up HTTPS inspection when first asked.</summary>
    public bool InspectionSetupDismissed { get; init; }
}
