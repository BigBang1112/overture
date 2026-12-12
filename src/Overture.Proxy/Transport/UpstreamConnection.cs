using System.Net.Sockets;
using Overture.Contracts.Captures;

namespace Overture.Proxy.Transport;

internal sealed class UpstreamConnection(string host, int port, Socket socket, Stream stream, CapturedTls? tls)
    : IAsyncDisposable
{
    public HttpConnection Transport { get; } = new(socket, stream);
    public CapturedTls? Tls { get; } = tls;

    public bool CanReuseFor(Uri address)
    {
        var upstream = Transport.Socket;
        if (port != address.Port || !string.Equals(host, address.IdnHost, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (upstream.Poll(0, SelectMode.SelectRead) && (upstream.Available == 0 || Tls is null))
        {
            // An idle HTTP origin cannot send a response until another request is sent.
            // An idle TLS connection can still have post-handshake records.
            return false;
        }

        if (!Transport.Input.TryRead(out var result))
        {
            return true;
        }

        var reusable = result.Buffer.IsEmpty && !result.IsCanceled && !result.IsCompleted;
        Transport.Input.AdvanceTo(result.Buffer.Start);
        return reusable;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await Transport.DisposeAsync();
        }
        finally
        {
            try
            {
                await Transport.Stream.DisposeAsync();
            }
            finally
            {
                Transport.Socket.Dispose();
            }
        }
    }
}
