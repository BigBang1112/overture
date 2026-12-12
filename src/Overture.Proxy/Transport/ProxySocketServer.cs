using System.Net.Sockets;
using Overture.Proxy.Http;

namespace Overture.Proxy.Transport;

internal sealed class ProxySocketServer(TcpListener listener, HttpForwarder http, ILogger logger)
{
    private const int MaxConnections = 128;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var clients = new List<Task>();
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            while (true)
            {
                clients.RemoveAll(task => task.IsCompletedSuccessfully);
                if (clients.Count >= MaxConnections)
                {
                    await Task.WhenAny(clients).WaitAsync(cancellationToken);
                    continue;
                }

                var socket = await listener.AcceptSocketAsync(cancellationToken);
                clients.Add(HandleAsync(socket, stopping.Token));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            await stopping.CancelAsync();
            await Task.WhenAll(clients);
        }
    }

    private async Task HandleAsync(Socket socket, CancellationToken cancellationToken)
    {
        using (socket)
        {
            try
            {
                socket.NoDelay = true;
                await using var stream = new NetworkStream(socket, ownsSocket: false);
                await using var connection = new HttpConnection(socket, stream, ClientProcessLookup.Resolve(socket));
                await http.ServeAsync(connection, null, cancellationToken);
            }
            catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException)
            {
                // A client disconnect or proxy shutdown ends only this connection.
            }
            catch (Exception exception)
            {
                ProxyLog.ForwardingFailed(logger, exception.GetType().FullName);
            }
        }
    }
}
