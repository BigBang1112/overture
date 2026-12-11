namespace Overture.Desktop.Logging;

internal static class LogDirectory
{
    /// <summary>Overrides the log folder, for tests and portable setups.</summary>
    public const string OverrideVariable = "OVERTURE_LOG_DIRECTORY";

    public static string Resolve()
    {
        if (Environment.GetEnvironmentVariable(OverrideVariable) is { Length: > 0 } configured)
        {
            return configured;
        }

        var appData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create);
        return Path.Combine(appData, "Overture", "logs");
    }
}
