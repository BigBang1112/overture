using System.Diagnostics;
using System.Net.Sockets;

namespace Overture.Proxy;

internal static class UpstreamConnector
{
    /// <summary>Opens upstream TCP connections the same way SocketsHttpHandler does, and times them.</summary>
    public static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        Socket? socket = null;
        NetworkStream stream;
        try
        {
            socket = new Socket(SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true
            };
            await socket.ConnectAsync(context.DnsEndPoint, cancellationToken);
            stream = new NetworkStream(socket, ownsSocket: true);
            socket = null;
        }
        finally
        {
            socket?.Dispose();
        }

        if (context.InitialRequestMessage.Options.TryGetValue(UpstreamConnection.Key, out var connection))
        {
            connection.ConnectTime = Stopwatch.GetElapsedTime(started);
        }

        return stream;
    }
}
