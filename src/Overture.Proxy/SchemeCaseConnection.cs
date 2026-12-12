using System.IO.Pipelines;
using Microsoft.AspNetCore.Connections;

namespace Overture.Proxy;

/// <summary>
/// Serves a connection whose requests write the URL scheme in uppercase, such as <c>GET HTTP://host/</c>. The
/// client's bytes pass through a <see cref="SchemeCaseNormalizer"/> before Kestrel parses them.
/// </summary>
internal static class SchemeCaseConnection
{
    public static async Task RunAsync(ConnectionContext connection, ConnectionDelegate next)
    {
        var original = connection.Transport;
        var normalized = new Pipe();
        var pump = PumpAsync(original.Input, normalized.Writer);
        connection.Transport = new DuplexPipe(normalized.Reader, original.Output);
        connection.Items[SchemeCaseNormalizer.ItemKey] = true;
        try
        {
            await next(connection);
        }
        finally
        {
            connection.Transport = original;
            connection.Items.Remove(SchemeCaseNormalizer.ItemKey);
            original.Input.CancelPendingRead();
            await normalized.Reader.CompleteAsync();
            await pump;
        }
    }

    private static async Task PumpAsync(PipeReader input, PipeWriter output)
    {
        var normalizer = new SchemeCaseNormalizer();
        Exception? failure = null;
        try
        {
            while (true)
            {
                var result = await input.ReadAsync();
                var buffer = result.Buffer;
                foreach (var segment in buffer)
                {
                    var memory = output.GetMemory(segment.Length);
                    segment.CopyTo(memory);
                    normalizer.Process(memory.Span[..segment.Length]);
                    output.Advance(segment.Length);
                }

                input.AdvanceTo(buffer.End);
                var flush = await output.FlushAsync();
                if (result.IsCompleted || result.IsCanceled || flush.IsCompleted)
                {
                    break;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException or InvalidOperationException)
        {
            // The client reset or Kestrel aborted the connection; ConnectionAbortedException is an
            // OperationCanceledException. Hand the failure to the parser, which reports it as a closed connection.
            failure = exception;
        }
        finally
        {
            // Always end the parser's input, or it would wait for more bytes that can never arrive.
            await output.CompleteAsync(failure);
        }
    }
}
