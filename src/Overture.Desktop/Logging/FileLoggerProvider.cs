using System.Collections.Concurrent;
using System.Text;

namespace Overture.Desktop.Logging;

/// <summary>
/// Writes JSON log lines to size-limited, rotating files on a background thread. Callers never wait: when the
/// queue is full, lines are dropped and counted.
/// </summary>
internal sealed class FileLoggerProvider : ILoggerProvider
{
    public const string FileName = "overture.log";
    private const int QueueCapacity = 2048;
    private const int RetainedFiles = 3;
    private readonly BlockingCollection<string> _lines = new(QueueCapacity);
    private readonly Thread _writer;
    private readonly long _maxFileSize;
    private long _dropped;

    public FileLoggerProvider(string directory, long maxFileSize = 1024 * 1024)
    {
        Directory = directory;
        _maxFileSize = maxFileSize;
        _writer = new Thread(WriteLines)
        {
            IsBackground = true,
            Name = "Overture log writer"
        };
        _writer.Start();
    }

    public string Directory { get; }

    public ILogger CreateLogger(string categoryName)
    {
        return new FileLogger(categoryName, this);
    }

    /// <summary>Queues a complete JSON line, such as one forwarded from a child process.</summary>
    public void Write(string line)
    {
        if (!_lines.TryAdd(line))
        {
            Interlocked.Increment(ref _dropped);
        }
    }

    public void Dispose()
    {
        _lines.CompleteAdding();
        _writer.Join(TimeSpan.FromSeconds(2));
        _lines.Dispose();
    }

    private void WriteLines()
    {
        FileStream? file = null;
        try
        {
            foreach (var line in _lines.GetConsumingEnumerable())
            {
                file = WriteLine(file, line);
                var dropped = Interlocked.Exchange(ref _dropped, 0);
                if (dropped > 0)
                {
                    file = WriteLine(file, FileLogger.FormatDropped(dropped));
                }

                if (_lines.Count == 0)
                {
                    file?.Flush();
                }
            }
        }
        finally
        {
            file?.Dispose();
        }
    }

    private FileStream? WriteLine(FileStream? file, string line)
    {
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        try
        {
            if (file is not null && file.Length + bytes.Length > _maxFileSize)
            {
                file.Dispose();
                file = null;
                Rotate();
            }

            file ??= Open();
            file.Write(bytes);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Logging is best effort: an unwritable folder must not take the app down.
            file?.Dispose();
            file = null;
        }

        return file;
    }

    private FileStream Open()
    {
        System.IO.Directory.CreateDirectory(Directory);
        return new FileStream(
            Path.Combine(Directory, FileName), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
    }

    private void Rotate()
    {
        var current = Path.Combine(Directory, FileName);
        for (var index = RetainedFiles - 1; index >= 1; index--)
        {
            var source = index == 1 ? current : RotatedPath(index - 1);
            if (File.Exists(source))
            {
                File.Move(source, RotatedPath(index), overwrite: true);
            }
        }
    }

    private string RotatedPath(int index)
    {
        return Path.Combine(Directory, $"overture.{index}.log");
    }
}
