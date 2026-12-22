using Overture.Contracts.Captures;

namespace Overture.Proxy.Capture;

/// <summary>
/// Writes every byte of a body to its file as it passes through. Writes go to the file cache, so recording keeps
/// up with forwarding; if the disk fails, forwarding continues and the capture says the body is incomplete.
/// </summary>
internal sealed class BodyRecorder(string path)
{
    private readonly Lock _gate = new();
    private FileStream? _file;
    private long _length;
    private bool _isComplete;
    private bool _created;
    private bool _failed;
    private bool _closed;

    public void Record(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return;
        }

        lock (_gate)
        {
            _length += data.Length;
            if (_failed || _closed)
            {
                _failed = true;
                return;
            }

            try
            {
                _file ??= Create();
                _file.Write(data);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Fail();
            }
        }
    }

    public void Complete()
    {
        lock (_gate)
        {
            _isComplete = true;
            Flush();
        }
    }

    /// <summary>Flushes the bytes so far to the file, so readers find all of <see cref="CapturedBody.Length"/>.</summary>
    public CapturedBody Snapshot()
    {
        lock (_gate)
        {
            Flush();
            return new CapturedBody(_length, _isComplete, _created ? path : null)
            {
                StorageFailed = _failed,
                IsInterrupted = _closed && !_isComplete
            };
        }
    }

    /// <summary>Closes the file once the exchange is over; later bytes are counted as not stored.</summary>
    public void Close()
    {
        lock (_gate)
        {
            Flush();
            _file?.Dispose();
            _file = null;
            _closed = true;
        }
    }

    private FileStream Create()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var file = new FileStream(
            path, FileMode.CreateNew, FileAccess.Write, FileShare.Read | FileShare.Delete, 64 * 1024);
        _created = true;
        return file;
    }

    private void Flush()
    {
        try
        {
            _file?.Flush();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Fail();
        }
    }

    private void Fail()
    {
        _failed = true;
        try
        {
            _file?.Dispose();
        }
        catch (IOException)
        {
            // Disposing flushes again; the failure is already recorded.
        }

        _file = null;
    }
}
