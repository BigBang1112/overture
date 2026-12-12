using System.Text.Json;
using Overture.Contracts;

namespace Overture.Desktop.Settings;

/// <summary>Reads and writes <see cref="DesktopSettings"/> as JSON in Overture's data folder.</summary>
internal sealed class SettingsStore(ILogger logger)
{
    private const string FileName = "settings.json";
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    public string FilePath { get; } = Path.Combine(OvertureDirectories.Data, FileName);

    public DesktopSettings Load()
    {
        try
        {
            using var stream = File.OpenRead(FilePath);
            return JsonSerializer.Deserialize<DesktopSettings>(stream, SerializerOptions) ?? new DesktopSettings();
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return new DesktopSettings();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            DesktopLog.SettingsFailed(logger, exception.GetType().FullName);
            return new DesktopSettings();
        }
    }

    public void Save(DesktopSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temporary = FilePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings, SerializerOptions));
            File.Move(temporary, FilePath, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            DesktopLog.SettingsFailed(logger, exception.GetType().FullName);
        }
    }
}
