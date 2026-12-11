using Overture.Desktop.Logging;

namespace Overture.Tests;

public static class TestLogDirectory
{
    /// <summary>Keeps desktop logs written during tests out of the user's real log folder.</summary>
    [Before(HookType.TestSession)]
    public static void Configure()
    {
        Environment.SetEnvironmentVariable(
            LogDirectory.OverrideVariable,
            Path.Combine(Path.GetTempPath(), "Overture.Tests", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), "logs"));
    }
}
