using System.Net.Http;
using System.Net.Sockets;

namespace Overture.Proxy;

/// <summary>
/// Explains upstream failures for the inspector. The text goes into captures shown to the user, never into
/// diagnostic logs.
/// </summary>
internal static class FailureDescriptions
{
    public static string Describe(HttpRequestException exception)
    {
        var socketError = FindSocketError(exception);
        return exception.HttpRequestError switch
        {
            HttpRequestError.NameResolutionError => "The proxy could not resolve the server's host name.",
            HttpRequestError.ConnectionError => DescribeConnection(socketError),
            HttpRequestError.SecureConnectionError => "The TLS handshake with the server failed.",
            HttpRequestError.HttpProtocolError or HttpRequestError.InvalidResponse =>
                "The server sent a response that is not valid HTTP.",
            HttpRequestError.ResponseEnded => "The server closed the connection before it sent a complete response.",
            HttpRequestError.ConfigurationLimitExceeded =>
                "The server's response exceeded a proxy limit, such as the maximum header size.",
            _ => socketError is null
                ? "The request to the server failed."
                : DescribeConnection(socketError)
        };
    }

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

    private static SocketError? FindSocketError(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SocketException socketException)
            {
                return socketException.SocketErrorCode;
            }
        }

        return null;
    }
}
