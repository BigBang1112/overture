using System.IO.Pipelines;
using System.Net.Sockets;
using Overture.Contracts.Captures;
using Overture.Proxy.Http;

namespace Overture.Proxy.Transport;

/// <summary>One read buffer and one write stream, shared across every exchange on a connection.</summary>
internal sealed class HttpConnection(Socket socket, Stream stream, CapturedClientProcess? clientProcess = null) : IAsyncDisposable
{
    public Socket Socket { get; } = socket;
    public Stream Stream { get; } = stream;
    public CapturedClientProcess? ClientProcess { get; } = clientProcess;

    /// <summary>
    /// Set when the desktop asked the proxy to send this connection's request; such requests are captured even while
    /// recording is paused.
    /// </summary>
    public long? ResendId { get; init; }
    public PipeReader Input { get; } = HttpPipe.Open(stream);

    public ValueTask DisposeAsync()
    {
        return Input.CompleteAsync();
    }
}
