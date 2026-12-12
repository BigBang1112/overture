using System.IO.Pipelines;
using System.Net.Sockets;
using Overture.Proxy.Http;

namespace Overture.Proxy.Transport;

/// <summary>One read buffer and one write stream, shared across every exchange on a connection.</summary>
internal sealed class HttpConnection(Socket socket, Stream stream) : IAsyncDisposable
{
    public Socket Socket { get; } = socket;
    public Stream Stream { get; } = stream;
    public PipeReader Input { get; } = HttpPipe.Open(stream);

    public ValueTask DisposeAsync()
    {
        return Input.CompleteAsync();
    }
}
