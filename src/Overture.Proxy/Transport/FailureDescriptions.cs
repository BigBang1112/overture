using System.Globalization;
using System.Net.Sockets;
using Overture.Contracts.Captures;
using Overture.Proxy.Capture;
using Overture.Proxy.Http;

namespace Overture.Proxy.Transport;

/// <summary>
/// Explains upstream failures for the inspector. The text goes into captures shown to the user, never into
/// diagnostic logs.
/// </summary>
internal static class FailureDescriptions
{
    /// <summary>A client that leaves sooner than this more likely canceled the request than timed out.</summary>
    private static readonly TimeSpan ShortestLikelyTimeout = TimeSpan.FromSeconds(5);

    public static string DescribeConnection(SocketError? error)
    {
        return error switch
        {
            SocketError.ConnectionRefused => "The server refused the connection. Nothing is listening on that port.",
            SocketError.TimedOut => "Connecting to the server timed out.",
            SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain =>
                "The proxy could not resolve the server's host name.",
            SocketError.HostUnreachable or SocketError.NetworkUnreachable => "The server's network is unreachable.",
            SocketError.ConnectionReset => "The server reset the connection.",
            null => "The proxy could not connect to the server.",
            _ => $"The proxy could not connect to the server ({error})."
        };
    }

    /// <summary>Says when the client left, and that it probably timed out if it had waited long for a response.</summary>
    public static string DescribeClientLeft(ExchangeCapture capture)
    {
        var left = capture.ClientLeft ?? capture.Elapsed;
        var firstByte = capture.TimeToFirstByte;
        var waiting = firstByte is null || left < firstByte;
        var end = waiting ? "before the server responded" : "before the response finished";
        if (left < ShortestLikelyTimeout)
        {
            return $"The client closed the connection {end}.";
        }

        return string.Create(CultureInfo.InvariantCulture,
            $"The client closed the connection after about {left.TotalSeconds:0} s, {end}.") +
            (waiting ? " It probably timed out." : string.Empty);
    }

    /// <summary>Explains why reading from or writing to a connected server failed.</summary>
    public static (string Failure, FailureKind? Kind) DescribeServerFailure(IOException exception, bool responseStarted)
    {
        var end = responseStarted ? "before the response finished" : "before responding";
        return exception switch
        {
            HttpWireException when responseStarted =>
                ("The server closed the connection or sent an invalid response body.", null),
            HttpWireException => (exception.Message, null),
            { InnerException: SocketException { SocketErrorCode: SocketError.TimedOut } } =>
                ($"The connection to the server timed out {end}.", FailureKind.TimedOut),
            { InnerException: SocketException { SocketErrorCode: SocketError.ConnectionReset } } =>
                ($"The server reset the connection {end}.", FailureKind.ServerClosed),
            _ => ($"The server closed the connection {end}.", FailureKind.ServerClosed)
        };
    }
}
