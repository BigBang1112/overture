namespace Overture.Proxy;

/// <summary>
/// Connection setup measured for one forwarded request. SocketsHttpHandler opens a connection on behalf of the
/// request that needed it, but a request may still be served by another connection that freed up first, so the
/// timing is a close approximation rather than an exact attribution.
/// </summary>
internal sealed class UpstreamConnection
{
    public static readonly HttpRequestOptionsKey<UpstreamConnection> Key = new("Overture.UpstreamConnection");

    public TimeSpan? ConnectTime { get; set; }
}
