using System.Net;
using System.Net.Sockets;

namespace Overture.Proxy.Transport;

/// <summary>The bound loopback ports for the proxy and its sample origin.</summary>
internal sealed class ProxyEndpoints
{
    public int ProxyPort { get; set; }

    public int SamplePort { get; set; }

    public bool TargetsProxy(Uri address)
    {
        return address.IsLoopback && address.Port == ProxyPort;
    }

    public bool TargetsProxy(Socket socket)
    {
        return socket.RemoteEndPoint is IPEndPoint remote && remote.Port == ProxyPort &&
            IPAddress.IsLoopback(remote.Address.IsIPv4MappedToIPv6 ? remote.Address.MapToIPv4() : remote.Address);
    }
}
