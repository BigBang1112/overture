using System.Buffers;
using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using Overture.Proxy.Capture;

namespace Overture.Proxy.Http;

internal static class HttpWireBody
{
    public static async Task CopyAsync(
        HttpWireHead head, PipeReader input, Stream output, long? length, BodyRecorder? recording,
        CancellationToken cancellationToken)
    {
        if (head.IsChunked && length != 0)
        {
            await CopyChunksAsync(input, output, recording, cancellationToken);
        }
        else
        {
            await HttpPipe.CopyAsync(input, output, length, recording, null, cancellationToken);
        }

        recording?.Complete();
    }

    private static async Task CopyChunksAsync(
        PipeReader input, Stream output, BodyRecorder? recording, CancellationToken cancellationToken)
    {
        while (true)
        {
            var line = await ReadChunkLineAsync(input, 8192, cancellationToken);
            var size = ParseChunkSize(line);
            if (size == 0)
            {
                await CopyTrailersAsync(input, output, line, cancellationToken);
                return;
            }

            await output.WriteAsync(line, cancellationToken);
            await HttpPipe.CopyAsync(input, output, size, recording, null, cancellationToken);
            var end = await ReadChunkLineAsync(input, 2, cancellationToken);
            await output.WriteAsync(end, cancellationToken);
            await output.FlushAsync(cancellationToken);
        }
    }

    private static long ParseChunkSize(byte[] line)
    {
        var content = line.AsSpan(0, line.Length - 2);
        var separator = content.IndexOf((byte)';');
        var size = separator < 0 ? content : content[..separator];
        if (HttpWireHeader.HasInvalidValueBytes(content) ||
            !long.TryParse(Encoding.ASCII.GetString(size), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var length) ||
            length < 0)
        {
            throw new HttpWireException("Invalid HTTP chunk size.");
        }

        return length;
    }

    private static async Task CopyTrailersAsync(
        PipeReader input, Stream output, byte[] lastChunk, CancellationToken cancellationToken)
    {
        var ending = new ArrayBufferWriter<byte>();
        ending.Write(lastChunk);
        var remaining = 64 * 1024;
        while (true)
        {
            var line = await ReadChunkLineAsync(input, remaining, cancellationToken);
            remaining -= line.Length;
            if (line.Length == 2)
            {
                ending.Write(line);
                await output.WriteAsync(ending.WrittenMemory, cancellationToken);
                await output.FlushAsync(cancellationToken);
                return;
            }

            var trailer = HttpWireHeader.Parse(line);
            if (string.Equals(trailer.Name, "Content-Length", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trailer.Name, "Transfer-Encoding", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trailer.Name, "Host", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trailer.Name, "Proxy-Authorization", StringComparison.OrdinalIgnoreCase))
            {
                throw new HttpWireException("A trailer cannot change routing or message framing.");
            }

            ending.Write(line);
        }
    }

    private static async ValueTask<byte[]> ReadChunkLineAsync(PipeReader input, int limit, CancellationToken cancellationToken)
    {
        var line = await HttpPipe.ReadLineAsync(input, limit, cancellationToken);
        if (line is null || !line.AsSpan().EndsWith("\r\n"u8))
        {
            throw new HttpWireException("An HTTP chunk line is incomplete or does not end with CRLF.");
        }

        return line;
    }
}
