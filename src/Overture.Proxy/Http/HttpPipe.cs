using System.Buffers;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using Overture.Proxy.Capture;

namespace Overture.Proxy.Http;

internal static class HttpPipe
{
    public static PipeReader Open(Stream stream)
    {
        return PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
    }

    public static async ValueTask<byte[]?> ReadLineAsync(PipeReader input, int limit, CancellationToken cancellationToken)
    {
        var scanned = 0L;
        while (true)
        {
            var result = await input.ReadAsync(cancellationToken);
            var buffer = result.Buffer;
            var newline = buffer.Slice(scanned).PositionOf((byte)'\n');
            if (newline is { } position)
            {
                var end = buffer.GetPosition(1, position);
                var line = buffer.Slice(0, end);
                if (line.Length > limit)
                {
                    input.AdvanceTo(end);
                    throw new HttpWireException("An HTTP line or header section exceeded the size limit.");
                }

                var raw = line.ToArray();
                input.AdvanceTo(end);
                return raw;
            }

            var exceedsLimit = buffer.Length > limit;
            if (exceedsLimit || (result.IsCompleted && !buffer.IsEmpty))
            {
                input.AdvanceTo(buffer.End);
                throw new HttpWireException(exceedsLimit
                    ? "An HTTP line or header section exceeded the size limit."
                    : "An HTTP line ended before its line terminator.");
            }

            if (result.IsCompleted || result.IsCanceled)
            {
                input.AdvanceTo(buffer.End);
                cancellationToken.ThrowIfCancellationRequested();
                return null;
            }

            scanned = buffer.Length;
            input.AdvanceTo(buffer.Start, buffer.End);
        }
    }

    public static ReadOnlySpan<byte> WithoutLineEnding(ReadOnlySpan<byte> line)
    {
        return line.EndsWith("\r\n"u8) ? line[..^2] : line[..^1];
    }

    public static async Task CopyAsync(
        PipeReader input, Stream output, long? length, BodyRecorder? recording, StrongBox<long>? count,
        CancellationToken cancellationToken)
    {
        while (length != 0)
        {
            var result = await input.ReadAsync(cancellationToken);
            var buffer = result.Buffer;
            var bytes = length is { } remaining ? buffer.Slice(0, Math.Min(remaining, buffer.Length)) : buffer;
            var copied = bytes.Length;
            var consumed = buffer.Start;

            try
            {
                foreach (var segment in bytes)
                {
                    await output.WriteAsync(segment, cancellationToken);
                    recording?.Record(segment.Span);
                    if (count is not null)
                    {
                        count.Value += segment.Length;
                    }

                    consumed = buffer.GetPosition(segment.Length, consumed);
                }

                if (!bytes.IsEmpty)
                {
                    await output.FlushAsync(cancellationToken);
                }
            }
            finally
            {
                input.AdvanceTo(consumed);
            }

            length -= copied;
            if (result.IsCanceled)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return;
            }

            if (result.IsCompleted)
            {
                if (length is > 0)
                {
                    throw new EndOfStreamException("An HTTP body ended before its declared length.");
                }

                return;
            }
        }
    }

    public static async Task<bool> StartsWithTlsAsync(PipeReader input, CancellationToken cancellationToken)
    {
        var result = await input.ReadAsync(cancellationToken);
        var startsWithTls = !result.Buffer.IsEmpty && result.Buffer.FirstSpan[0] == 0x16;
        input.AdvanceTo(result.Buffer.Start);
        return startsWithTls;
    }
}
