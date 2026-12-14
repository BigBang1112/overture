using System.Net.Sockets;
using Overture.Contracts.Captures;

namespace Overture.Proxy.Tunnels;

/// <summary>
/// A fixed upstream authority and the TLS negotiated independently with the client, or none for a request Overture
/// sends itself.
/// </summary>
internal sealed class InspectedTunnel(
    string host, int port, CapturedTls? clientTls, Socket? initialSocket, TimeSpan initialConnectTime) : IDisposable
{
    private Socket? _initialSocket = initialSocket;

    public string Host { get; } = host;
    public string Authority { get; } = new UriBuilder(Uri.UriSchemeHttps, host, port).Uri.Authority;
    public CapturedTls? ClientTls { get; } = clientTls;
    public TimeSpan InitialConnectTime { get; } = initialConnectTime;

    public Socket? TakeSocket()
    {
        return Interlocked.Exchange(ref _initialSocket, null);
    }

    public void Dispose()
    {
        TakeSocket()?.Dispose();
    }
}
