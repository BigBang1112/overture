using Overture.Contracts;

namespace Overture.Proxy;

/// <summary>
/// Connection setup measured for one forwarded request. For plain HTTP, SocketsHttpHandler opens a connection on
/// behalf of the request that needed it, but may serve that request on another connection that freed up first, so
/// the timing is a close approximation. Inspected tunnels use one upstream connection at a time, so there it is exact.
/// </summary>
internal sealed class UpstreamConnection
{
    public static readonly HttpRequestOptionsKey<UpstreamConnection> Key = new("Overture.UpstreamConnection");

    public TimeSpan? ConnectTime { get; set; }

    public TimeSpan? TlsTime { get; set; }

    public CapturedTls? Tls { get; set; }

    /// <summary>Why the server's certificate was rejected, if it was.</summary>
    public string? TlsFailure { get; set; }
}
