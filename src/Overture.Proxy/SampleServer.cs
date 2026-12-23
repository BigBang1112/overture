using System.Buffers;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Overture.Contracts.Captures;
using Overture.Proxy.Http;

namespace Overture.Proxy;

/// <summary>
/// A loopback origin for Test capture, so users can check capture without an external site. It answers each request
/// with a small JSON document and closes the connection, which is all one test request needs.
/// </summary>
internal sealed class SampleServer(TcpListener listener)
{
    /// <summary>Test capture sends one request at a time; this leaves room for clients that open spare connections.</summary>
    private const int MaxConnections = 16;

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private static readonly CapturedHeader[] Headers =
    [
        new("Cache-Control", "no-store"),
        new("Content-Type", "application/json; charset=utf-8")
    ];

    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var clients = new List<Task>();
        try
        {
            while (true)
            {
                clients.RemoveAll(task => task.IsCompleted);
                if (clients.Count >= MaxConnections)
                {
                    await Task.WhenAny(clients).WaitAsync(cancellationToken);
                    continue;
                }

                var socket = await listener.AcceptSocketAsync(cancellationToken);
                clients.Add(AnswerAsync(socket, cancellationToken));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            await Task.WhenAll(clients);
        }
    }

    private static async Task AnswerAsync(Socket socket, CancellationToken cancellationToken)
    {
        using (socket)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(RequestTimeout);
            await using var stream = new NetworkStream(socket, ownsSocket: false);
            var input = HttpPipe.Open(stream);
            try
            {
                var wire = await HttpWireHead.ReadAsync(input, timeout.Token);
                if (wire is null)
                {
                    return;
                }

                var request = HttpRequestHead.Parse(wire);

                // Read the request's body, if it has one, so closing the connection doesn't reset it before the
                // client reads the answer.
                long? length = wire.IsChunked ? null : wire.ContentLength ?? 0;
                await HttpWireBody.CopyAsync(wire, input, Stream.Null, length, null, timeout.Token);

                var body = Describe(request);
                var head = HttpWireHead.CreateResponse(200, Headers, body.Length, closes: true);
                await head.WriteAsync(stream, null, null, request: false, timeout.Token);
                await stream.WriteAsync(body, timeout.Token);
                socket.Shutdown(SocketShutdown.Send);
            }
            catch (Exception exception) when (
                exception is IOException or SocketException or OperationCanceledException or HttpWireException)
            {
                // A request the sample can't read, a slow client, or shutdown ends only this connection.
            }
            finally
            {
                await input.CompleteAsync();
            }
        }
    }

    private static byte[] Describe(HttpRequestHead request)
    {
        // Written directly rather than serialized, so the proxy needs no reflection to answer.
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("message", "Overture test capture");
            json.WriteString("method", request.Method);
            json.WriteString("path", PathOf(request.Target));
            json.WriteString("receivedAt", DateTimeOffset.UtcNow);
            json.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>The path of a request target, without its query; the proxy sends targets in origin form.</summary>
    private static string PathOf(string target)
    {
        var path = target.StartsWith('/') || !Uri.TryCreate(target, UriKind.Absolute, out var address)
            ? target
            : address.PathAndQuery;
        return path.Split('?', 2)[0];
    }
}
