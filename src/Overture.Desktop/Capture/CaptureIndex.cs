using System.Text.Json;
using Overture.Contracts.Captures;

namespace Overture.Desktop.Capture;

/// <summary>
/// The file that lists a folder's saved captures, one JSON object per line. Each is written once the exchange ends, so
/// a crash loses at most the exchanges still in progress. Body files are named relative to the folder, which can move.
/// </summary>
internal sealed class CaptureIndex : IDisposable
{
    public const string FileName = "captures.jsonl";

    private readonly string _folder;
    private readonly FileStream _file;

    private CaptureIndex(string folder, FileStream file)
    {
        _folder = folder;
        _file = file;
    }

    public static bool Exists(string folder)
    {
        return File.Exists(Path.Combine(folder, FileName));
    }

    /// <summary>Starts a folder's list afresh.</summary>
    public static CaptureIndex Create(string folder)
    {
        // Unbuffered, so that every line is with the operating system as soon as it is written.
        var options = new FileStreamOptions
        {
            Mode = FileMode.Create,
            Access = FileAccess.Write,
            Share = FileShare.Read,
            BufferSize = 0
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        return new CaptureIndex(folder, new FileStream(Path.Combine(folder, FileName), options));
    }

    /// <summary>Adds a capture. A later line for the same id replaces an earlier one.</summary>
    public void Append(CapturedExchange capture)
    {
        var saved = capture with
        {
            RequestBody = WithFile(capture.RequestBody, Relative),
            ResponseBody = WithFile(capture.ResponseBody, Relative)
        };
        byte[] line = [.. JsonSerializer.SerializeToUtf8Bytes(saved, CaptureJsonContext.Default.CapturedExchange), (byte)'\n'];
        var start = _file.Position;
        try
        {
            _file.Write(line);
        }
        catch (IOException)
        {
            // Such as a full disk. Half a line would spoil the next one too.
            _file.SetLength(start);
            _file.Position = start;
            throw;
        }
    }

    public void Dispose()
    {
        _file.Dispose();
    }

    /// <summary>Reads a folder's captures, by id.</summary>
    /// <param name="skipped">How many lines couldn't be read, such as one a crash cut short.</param>
    public static IReadOnlyList<CapturedExchange> Read(string folder, out int skipped, CancellationToken cancellationToken)
    {
        skipped = 0;
        var captures = new SortedDictionary<long, CapturedExchange>();
        foreach (var line in File.ReadLines(Path.Combine(folder, FileName)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var capture = JsonSerializer.Deserialize(line, CaptureJsonContext.Default.CapturedExchange) ??
                    throw new JsonException();
                captures[capture.Id] = capture with
                {
                    RequestBody = WithFile(capture.RequestBody, file => Absolute(folder, file)),
                    ResponseBody = WithFile(capture.ResponseBody, file => Absolute(folder, file))
                };
            }
            catch (JsonException)
            {
                skipped++;
            }
        }

        return [.. captures.Values];
    }

    private static CapturedBody? WithFile(CapturedBody? body, Func<string, string?> change)
    {
        return body is { File: { } file } ? body with { File = change(file) } : body;
    }

    private string? Relative(string file)
    {
        return IsInside(_folder, file) ? Path.GetRelativePath(_folder, file).Replace('\\', '/') : null;
    }

    /// <summary>The body's full path, or null for one outside the folder, which Overture never writes.</summary>
    private static string? Absolute(string folder, string file)
    {
        var path = Path.GetFullPath(Path.Combine(folder, file));
        return IsInside(folder, path) ? path : null;
    }

    private static bool IsInside(string folder, string file)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return Path.GetFullPath(file).StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, comparison);
    }
}
