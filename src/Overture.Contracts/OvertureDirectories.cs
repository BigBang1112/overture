namespace Overture.Contracts;

/// <summary>Where Overture keeps per-user data, shared by the desktop and its child processes.</summary>
public static class OvertureDirectories
{
    /// <summary>Overrides the data folder, for tests and portable setups.</summary>
    public const string DataOverrideVariable = "OVERTURE_DATA_DIRECTORY";

    public static string Data
    {
        get
        {
            if (Environment.GetEnvironmentVariable(DataOverrideVariable) is { Length: > 0 } configured)
            {
                return configured;
            }

            var appData = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create);
            return Path.Combine(appData, "Overture");
        }
    }

    public static string CertificateAuthority => Path.Combine(Data, "ca");

    /// <summary>Captured bodies, in one folder per running desktop or proxy, removed when it exits.</summary>
    public static string Captures => Path.Combine(Data, "captures");

    /// <summary>The user's C# rules script.</summary>
    public static string RulesScript => Path.Combine(Data, "rules.csx");
}
