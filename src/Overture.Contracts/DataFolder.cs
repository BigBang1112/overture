namespace Overture.Contracts;

/// <summary>
/// Where Overture keeps per-user data. Each program resolves it once where it starts and passes it on: the desktop
/// and the helper from the environment, the proxy from the desktop's command line.
/// </summary>
public sealed class DataFolder(string root)
{
    /// <summary>Overrides the data folder, for tests and portable setups.</summary>
    public const string OverrideVariable = "OVERTURE_DATA_DIRECTORY";

    /// <summary>The proxy's command-line option naming the desktop's data folder.</summary>
    public const string Option = "--data";

    public string Root { get; } = Path.GetFullPath(root);

    public string CertificateAuthority => Path.Combine(Root, "ca");

    /// <summary>Captured bodies, in one folder per running desktop or proxy, removed when it exits.</summary>
    public string Captures => Path.Combine(Root, "captures");

    /// <summary>The user's C# rules script.</summary>
    public string RulesScript => Path.Combine(Root, "rules.csx");

    /// <summary>The desktop's settings, as JSON.</summary>
    public string Settings => Path.Combine(Root, "settings.json");

    /// <summary>The folder <see cref="OverrideVariable"/> names, or the user's local application data.</summary>
    public static DataFolder FromEnvironment()
    {
        if (Environment.GetEnvironmentVariable(OverrideVariable) is { Length: > 0 } configured)
        {
            return new DataFolder(configured);
        }

        var appData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create);
        return new DataFolder(Path.Combine(appData, "Overture"));
    }

    /// <summary>The folder the command line names with <see cref="Option"/>, or else the one from the environment.</summary>
    public static DataFolder FromArguments(IReadOnlyList<string> arguments)
    {
        for (var index = 0; index + 1 < arguments.Count; index++)
        {
            if (arguments[index] == Option && arguments[index + 1].Length > 0)
            {
                return new DataFolder(arguments[index + 1]);
            }
        }

        return FromEnvironment();
    }
}
