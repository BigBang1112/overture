namespace Overture.Proxy.Throttling;

/// <summary>
/// Passes writes to another stream no faster than a <see cref="BandwidthPacer"/> allows, or at full speed without
/// one. Reads pass straight through, and disposing it leaves the other stream open.
/// </summary>
internal sealed class ThrottledStream(Stream inner, BandwidthPacer? pacer) : Stream
{
    /// <summary>
    /// Whether an asynchronous write or flush failed, which tells a lost receiver from a lost sender when copying.
    /// </summary>
    public bool WriteFailed { get; private set; }

    public override bool CanRead => inner.CanRead;

    public override bool CanSeek => false;

    public override bool CanWrite => inner.CanWrite;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush()
    {
        inner.Flush();
    }

    public override async Task FlushAsync(CancellationToken cancellationToken)
    {
        try
        {
            await inner.FlushAsync(cancellationToken);
        }
        catch (IOException)
        {
            WriteFailed = true;
            throw;
        }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        return inner.Read(buffer, offset, count);
    }

    public override int Read(Span<byte> buffer)
    {
        return inner.Read(buffer);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        return inner.ReadAsync(buffer, offset, count, cancellationToken);
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        return inner.ReadAsync(buffer, cancellationToken);
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        throw new NotSupportedException();
    }

    public override void SetLength(long value)
    {
        throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        Write(buffer.AsSpan(offset, count));
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (pacer is null)
        {
            inner.Write(buffer);
            return;
        }

        while (!buffer.IsEmpty)
        {
            var chunk = buffer[..Math.Min(buffer.Length, pacer.ChunkSize)];
            var wait = pacer.Reserve(chunk.Length);
            if (wait > TimeSpan.Zero)
            {
                Thread.Sleep(wait);
            }

            inner.Write(chunk);
            buffer = buffer[chunk.Length..];
        }
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        return WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (pacer is null)
        {
            await WriteInnerAsync(buffer, cancellationToken);
            return;
        }

        while (!buffer.IsEmpty)
        {
            var chunk = buffer[..Math.Min(buffer.Length, pacer.ChunkSize)];
            var wait = pacer.Reserve(chunk.Length);
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, cancellationToken);
            }

            await WriteInnerAsync(chunk, cancellationToken);
            buffer = buffer[chunk.Length..];
        }
    }

    private async ValueTask WriteInnerAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
    {
        try
        {
            await inner.WriteAsync(buffer, cancellationToken);
        }
        catch (IOException)
        {
            WriteFailed = true;
            throw;
        }
    }
}
