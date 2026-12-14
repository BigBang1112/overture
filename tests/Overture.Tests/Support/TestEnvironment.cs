using System.Globalization;
using Overture.Contracts;
using Overture.Desktop.Logging;
using Overture.Proxy.Tunnels;

namespace Overture.Tests.Support;

/// <summary>
/// Keeps everything tests write out of the user's real folders, and lets proxies started by tests trust the test
/// origin's certificate authority for upstream connections without touching any system trust store.
/// </summary>
public static class TestEnvironment
{
    public static string Root { get; } = Path.Combine(
        Path.GetTempPath(), "Overture.Tests", Environment.ProcessId.ToString(CultureInfo.InvariantCulture));

    public static string RootCertificatePath { get; } = Path.Combine(Root, "test-root.pem");

    [Before(HookType.TestSession)]
    public static void Configure()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(RootCertificatePath, TestCertificate.Root.ExportCertificatePem());
        Environment.SetEnvironmentVariable(LogDirectory.OverrideVariable, Path.Combine(Root, "logs"));
        // The desktop's folder for tests that start the app; anything that still looked the folder up would find it too.
        Environment.SetEnvironmentVariable(DataFolder.OverrideVariable, DesktopTests.Data.Root);
        Environment.SetEnvironmentVariable(UpstreamTrust.ExtraRootsVariable, RootCertificatePath);
    }

    [After(HookType.TestSession)]
    public static void CleanUp()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A proxy that is still exiting can hold a log file open; the temp folder is cleaned eventually.
        }
    }

    /// <summary>A data folder of its own, so certificate authorities created by one test don't affect another.</summary>
    public static string CreateDataDirectory()
    {
        var directory = Path.Combine(Root, "data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}
