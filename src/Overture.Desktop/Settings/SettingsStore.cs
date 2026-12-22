using System.Text.Json;
using Overture.Contracts;
using Overture.Contracts.Rules;

namespace Overture.Desktop.Settings;

/// <summary>
/// Holds the desktop's settings and saves every change as JSON in Overture's data folder. Everything that changes
/// settings goes through one store, so changes to different settings never overwrite each other.
/// </summary>
internal sealed class SettingsStore
{
    private readonly ILogger _logger;

    /// <param name="filePath">The settings file; see <see cref="DataFolder.Settings"/>.</param>
    public SettingsStore(ILogger logger, string filePath)
    {
        _logger = logger;
        FilePath = filePath;
        Current = Load();
    }

    /// <summary>Raised after <see cref="Current"/> changes.</summary>
    public event EventHandler? Changed;

    public string FilePath { get; }

    public DesktopSettings Current { get; private set; }

    /// <summary>Whether saved settings exist but couldn't be read, so <see cref="Current"/> isn't what the user chose.</summary>
    public bool LoadFailed { get; private set; }

    public void Update(Func<DesktopSettings, DesktopSettings> change)
    {
        var changed = change(Current);
        if (changed != Current)
        {
            Current = changed;
            Save(changed);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private DesktopSettings Load()
    {
        try
        {
            using var stream = File.OpenRead(FilePath);
            var settings = JsonSerializer.Deserialize(stream, SettingsJsonContext.Default.DesktopSettings) ?? new DesktopSettings();
            if (!ProxyPort.IsValid(settings.ProxyPort))
            {
                settings = settings with { ProxyPort = ProxyPort.Default };
            }

            return RuleLimits.IsValidBodyLimit(settings.RulesBodyLimitMiB)
                ? settings
                : settings with { RulesBodyLimitMiB = RuleLimits.DefaultBodyMiB };
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return new DesktopSettings();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            LoadFailed = true;
            DesktopLog.SettingsFailed(_logger, exception.GetType().FullName);
            return new DesktopSettings();
        }
    }

    private void Save(DesktopSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temporary = FilePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings, SettingsJsonContext.Default.DesktopSettings));
            File.Move(temporary, FilePath, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            DesktopLog.SettingsFailed(_logger, exception.GetType().FullName);
        }
    }
}
