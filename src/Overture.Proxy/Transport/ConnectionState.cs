using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Overture.Proxy.Transport;

internal static class ConnectionState
{
    /// <summary>
    /// Whether the peer closed its side of a connection, even with received bytes still unread. This reads the
    /// system's connection table, so use it only when the socket itself can't tell.
    /// </summary>
    public static bool IsClosedByPeer(Socket socket)
    {
        if (socket.LocalEndPoint is not IPEndPoint local || socket.RemoteEndPoint is not IPEndPoint remote)
        {
            return false;
        }

        try
        {
            return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections().Any(connection =>
                connection.State == TcpState.CloseWait &&
                connection.LocalEndPoint.Port == local.Port && connection.RemoteEndPoint.Port == remote.Port &&
                IsSame(connection.LocalEndPoint.Address, local.Address) &&
                IsSame(connection.RemoteEndPoint.Address, remote.Address));
        }
        catch (Exception exception) when (exception is NetworkInformationException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private static bool IsSame(IPAddress left, IPAddress right)
    {
        return left.MapToIPv6().Equals(right.MapToIPv6());
    }
}
