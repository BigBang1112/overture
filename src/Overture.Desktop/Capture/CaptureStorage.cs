using System.Diagnostics;
using System.Globalization;
using Overture.Contracts;
using Overture.Contracts.Captures;

namespace Overture.Desktop.Capture;

/// <summary>
/// The desktop's folder of captured bodies. Each proxy run writes to its own subfolder, so bodies outlive the run
/// that captured them; the whole folder goes when the desktop closes, and folders left by crashed runs go at the
/// next start. A folder that lists its captures in a <see cref="CaptureIndex"/> can stay for later runs instead.
/// </summary>
internal sealed class CaptureStorage : IDisposable
{
    private const string DesktopPrefix = "desktop-";
    private const string ProxyPrefix = "proxy-";
    private const string SavedPrefix = "saved-";
    private int _runs;

    public CaptureStorage(string root)
    {
        Root = root;
    }

    public string Root { get; private set; }

    /// <summary>The folders of captures that earlier runs saved.</summary>
    public IReadOnlyList<string> SavedFolders { get; private init; } = [];

    /// <summary>Creates this process's folder after removing folders that no running Overture owns.</summary>
    /// <param name="captures">The folder for every Overture's captures; see <see cref="DataFolder.Captures"/>.</param>
    /// <param name="keepSaved">Whether to leave the folders of saved captures.</param>
    public static CaptureStorage ForThisProcess(string captures, bool keepSaved)
    {
        var saved = DeleteAbandoned(captures, keepSaved);
        using var self = Process.GetCurrentProcess();
        var started = self.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture);
        return new CaptureStorage(
            Path.Combine(captures, $"{DesktopPrefix}{Environment.ProcessId}-{started}-{Guid.NewGuid():N}"))
        {
            SavedFolders = saved
        };
    }

    /// <summary>Creates the folder, which only the user can open.</summary>
    public void EnsureRoot()
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(Root);
        }
        else
        {
            Directory.CreateDirectory(Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>Marks the folder as saved captures rather than what a crashed run left behind.</summary>
    public void Keep()
    {
        var saved = Path.Combine(Path.GetDirectoryName(Root)!, SavedPrefix + Path.GetFileName(Root)[DesktopPrefix.Length..]);
        try
        {
            Directory.Move(Root, saved);
            Root = saved;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A file is still open. The next run finds the captures under the old name too.
        }
    }

    /// <summary>Deletes the files in a folder of saved captures that none of its captures use.</summary>
    public static void DeleteUnlisted(string folder, IEnumerable<CapturedExchange> captures)
    {
        var listed = captures
            .SelectMany(capture => new[] { capture.RequestBody?.File, capture.ResponseBody?.File })
            .OfType<string>()
            .Append(Path.Combine(folder, CaptureIndex.FileName))
            .Select(Path.GetFullPath)
            .ToHashSet(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        try
        {
            foreach (var file in Directory.EnumerateFiles(Path.GetFullPath(folder), "*", SearchOption.AllDirectories))
            {
                if (!listed.Contains(file))
                {
                    TryDeleteFile(file);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The next run tries again.
        }
    }

    /// <summary>A new, empty folder for the next proxy run.</summary>
    public string NextRunFolder()
    {
        _runs++;
        EnsureRoot();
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

    /// <summary>Removes folders that no running Overture owns, and returns the saved ones it left.</summary>
    private static List<string> DeleteAbandoned(string captures, bool keepSaved)
    {
        var saved = new List<string>();
        if (!Directory.Exists(captures))
        {
            return saved;
        }

        foreach (var folder in Directory.EnumerateDirectories(captures))
        {
            var name = Path.GetFileName(folder);
            if (!name.StartsWith(SavedPrefix, StringComparison.Ordinal) && IsOwnedByRunningProcess(name))
            {
                continue;
            }

            if (keepSaved && CaptureIndex.Exists(folder))
            {
                saved.Add(folder);
            }
            else
            {
                CaptureFolder.TryDelete(folder);
            }
        }

        return saved;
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
