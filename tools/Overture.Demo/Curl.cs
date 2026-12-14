using System.Diagnostics;

namespace Overture.Demo;

/// <summary>Sends demo requests with curl, so the Process column shows a client people know.</summary>
internal static class Curl
{
    public static async Task SendAsync(int proxyPort, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo("curl") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in (string[])
            [
                "--silent", "--output", OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
                // Loopback addresses skip the proxy when NO_PROXY lists them.
                "--noproxy", "", "--proxy", $"http://127.0.0.1:{proxyPort}", .. arguments
            ])
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("curl did not start.");
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"curl exited with code {process.ExitCode}.");
        }
    }
}
