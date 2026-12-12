namespace Overture.Contracts.Captures;

public sealed record CaptureTimings
{
    /// <summary>DNS and TCP connection time when this exchange opened a new upstream connection.</summary>
    public double? ConnectMilliseconds { get; init; }

    /// <summary>TLS handshake time with the server when this exchange opened a new upstream connection.</summary>
    public double? TlsHandshakeMilliseconds { get; init; }

    /// <summary>Whether the exchange used an existing upstream connection, so there was no connection time.</summary>
    public bool ConnectionReused { get; init; }

    public double? TimeToFirstByteMilliseconds { get; init; }

    public double? DownloadMilliseconds { get; init; }

    public double? TotalMilliseconds { get; init; }
}
