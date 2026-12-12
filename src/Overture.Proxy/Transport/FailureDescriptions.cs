using System.Net.Sockets;

namespace Overture.Proxy.Transport;

/// <summary>
/// Explains upstream failures for the inspector. The text goes into captures shown to the user, never into
/// diagnostic logs.
/// </summary>
internal static class FailureDescriptions
{
    public static string DescribeConnection(SocketError? error)
    {
        return error switch
        {
            SocketError.ConnectionRefused => "The server refused the connection; nothing is listening on that port.",
            SocketError.TimedOut => "Connecting to the server timed out.",
            SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain =>
                "The proxy could not resolve the server's host name.",
            SocketError.HostUnreachable or SocketError.NetworkUnreachable => "The server's network is unreachable.",
            SocketError.ConnectionReset => "The server reset the connection.",
            null => "The proxy could not connect to the server.",
            _ => $"The proxy could not connect to the server ({error})."
        };
    }

}
