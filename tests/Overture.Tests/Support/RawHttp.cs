using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Overture.Tests.Support;

/// <summary>Speaks HTTP/1.1 to the proxy byte by byte, for cases a normal client never produces.</summary>
internal sealed class RawHttp : IDisposable
{
    private readonly TcpClient _client = new();
    private NetworkStream? _stream;

    /// <summary>The connection itself, for speaking another protocol, such as TLS, once a tunnel is open.</summary>
    public Stream Stream => _stream!;

    public static async Task<RawHttp> ConnectAsync(int port, CancellationToken cancellationToken)
    {
        var raw = new RawHttp();
        await raw._client.ConnectAsync(IPAddress.Loopback, port, cancellationToken);
        raw._stream = raw._client.GetStream();
        return raw;
    }

    public async Task SendAsync(string text, CancellationToken cancellationToken)
    {
        await _stream!.WriteAsync(Encoding.UTF8.GetBytes(text), cancellationToken);
        await _stream.FlushAsync(cancellationToken);
    }

    /// <summary>Reads a response head, up to and including the blank line.</summary>
    public async Task<string> ReadHeadAsync(CancellationToken cancellationToken)
    {
        var head = new List<byte>();
        var buffer = new byte[1];
        while (!EndsWithBlankLine(head))
        {
            if (await _stream!.ReadAsync(buffer, cancellationToken) == 0)
            {
                break;
            }

            head.Add(buffer[0]);
        }

        return Encoding.ASCII.GetString(head.ToArray());
    }

    /// <summary>Reads until the peer closes the connection.</summary>
    public async Task<string> ReadToEndAsync(CancellationToken cancellationToken)
    {
        using var output = new MemoryStream();
        await _stream!.CopyToAsync(output, cancellationToken);
        return Encoding.UTF8.GetString(output.ToArray());
    }

    /// <summary>Closes the sending side only, so responses can still arrive.</summary>
    public void CloseSending()
    {
        _client.Client.Shutdown(SocketShutdown.Send);
    }

    /// <summary>Resets the connection, as a client does that closes without reading everything.</summary>
    public void Reset()
    {
        _client.Client.LingerState = new LingerOption(true, 0);
        _client.Close();
    }

    public void Dispose()
    {
        _stream?.Dispose();
        _client.Dispose();
    }

    private static bool EndsWithBlankLine(List<byte> bytes)
    {
        return bytes.Count >= 4 &&
            bytes[^4] == '\r' && bytes[^3] == '\n' && bytes[^2] == '\r' && bytes[^1] == '\n';
    }
}
