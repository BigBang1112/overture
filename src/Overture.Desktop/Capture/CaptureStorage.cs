using System.Diagnostics;
using System.Globalization;
using Overture.Contracts;
using Overture.Contracts.Captures;

namespace Overture.Desktop.Capture;

/// <summary>
/// The desktop's folder of captured bodies. Each proxy run writes to its own subfolder, so bodies outlive the run
/// that captured them; the whole folder goes when the desktop closes, and folders left by crashed runs go at the
/// next start.
/// </summary>
internal sealed class CaptureStorage : IDisposable
{
    private const string DesktopPrefix = "desktop-";
    private const string ProxyPrefix = "proxy-";
    private int _runs;

    public CaptureStorage(string root)
    {
        Root = root;
    }

    public string Root { get; }

    /// <summary>Creates this process's folder after removing folders that no running Overture owns.</summary>
    /// <param name="captures">The folder for every Overture's captures; see <see cref="DataFolder.Captures"/>.</param>
    public static CaptureStorage ForThisProcess(string captures)
    {
        DeleteAbandoned(captures);
        using var self = Process.GetCurrentProcess();
        var started = self.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture);
        return new CaptureStorage(
            Path.Combine(captures, $"{DesktopPrefix}{Environment.ProcessId}-{started}-{Guid.NewGuid():N}"));
    }

    /// <summary>A new, empty folder for the next proxy run.</summary>
    public string NextRunFolder()
    {
        _runs++;
        var folder = Path.Combine(Root, $"run-{_runs.ToString(CultureInfo.InvariantCulture)}");
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>Removes the body files of captures that are no longer listed, without waiting for the disk.</summary>
    public static Task DeleteBodiesAsync(IReadOnlyList<CapturedExchange> captures)
    {
        return Task.Run(() =>
        {
            foreach (var capture in captures)
            {
                TryDeleteFile(capture.RequestBody?.File);
                TryDeleteFile(capture.ResponseBody?.File);
            }
        });
    }

    public void Dispose()
    {
        CaptureFolder.TryDelete(Root);
    }

    private static void DeleteAbandoned(string captures)
    {
        if (!Directory.Exists(captures))
        {
            return;
        }

        foreach (var folder in Directory.EnumerateDirectories(captures))
        {
            if (!IsOwnedByRunningProcess(Path.GetFileName(folder)))
            {
                CaptureFolder.TryDelete(folder);
            }
        }
    }

    /// <summary>Whether a folder belongs to a desktop or proxy that is still running, judging by its name.</summary>
    private static bool IsOwnedByRunningProcess(string name)
    {
        var desktop = name.StartsWith(DesktopPrefix, StringComparison.Ordinal);
        if (!desktop && !name.StartsWith(ProxyPrefix, StringComparison.Ordinal))
        {
            return true;
        }

        var parts = name[(desktop ? DesktopPrefix : ProxyPrefix).Length..].Split('-');
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var processId))
        {
            return true;
        }

        try
        {
            using var process = Process.GetProcessById(processId);
            if (!desktop || parts.Length < 2 ||
                !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var started))
            {
                return true;
            }

            // A reused process id belongs to another program that started at a different time.
            return Math.Abs(process.StartTime.ToUniversalTime().Ticks - started) < TimeSpan.TicksPerSecond;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // The process exists but can't be inspected; leave its folder alone.
            return true;
        }
    }

    private static void TryDeleteFile(string? path)
    {
        if (path is null)
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A body still being written is removed with its run folder when the desktop closes.
        }
    }
}
