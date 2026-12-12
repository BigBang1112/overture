using System.Text;
using Overture.Proxy.Tunnels;

namespace Overture.Proxy.Http;

internal sealed record HttpRequestHead(HttpWireHead Wire, string Method, string Target, string Version)
{
    public static HttpRequestHead Parse(HttpWireHead wire)
    {
        var line = wire.StartLine;
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts is not [var method, var target, "HTTP/1.1" or "HTTP/1.0"] ||
            line.StartsWith(' ') || line.EndsWith(' ') ||
            !HttpWireHeader.IsToken(Encoding.Latin1.GetBytes(method)) ||
            target.Any(character => character <= ' ' || character >= 127 || character is '\\' or '#'))
        {
            throw new HttpWireException("Invalid HTTP request line.");
        }

        var hosts = wire.Values("Host").ToArray();
        if (hosts.Length > 1 || (hosts.Length == 1 && hosts[0].Length == 0))
        {
            throw new HttpWireException("A request cannot have multiple or empty Host fields.");
        }

        if (wire.IsChunked && parts[2] == "HTTP/1.0")
        {
            throw new HttpWireException("HTTP/1.0 requests cannot use chunked transfer coding.");
        }

        return new HttpRequestHead(wire, method, target, parts[2]);
    }

    public (Uri Address, string OriginTarget, string? Host) Resolve(InspectedTunnel? tunnel)
    {
        if (tunnel is not null)
        {
            if (!Target.StartsWith('/') || !Uri.TryCreate($"https://{tunnel.Authority}{Target}", UriKind.Absolute, out var address))
            {
                throw new HttpWireException("Requests inside an HTTPS tunnel must target a path on the tunnel's host.");
            }

            var host = Wire.Values("Host").Any() ? null : tunnel.Authority;
            return (address, Target, host);
        }

        if (!Uri.TryCreate(Target, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new HttpWireException(
                "Overture is a forward proxy. Configure your client to use it as an HTTP proxy instead of sending requests to it directly.");
        }

        if (uri.Scheme == Uri.UriSchemeHttps)
        {
            throw new HttpWireException("Send HTTPS requests through the proxy with CONNECT.");
        }

        if (uri.UserInfo.Length != 0 || !Target.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            throw new HttpWireException("The request URL must have an HTTP authority without credentials.");
        }

        var afterScheme = Target.AsSpan("http://".Length);
        var pathIndex = afterScheme.IndexOfAny('/', '?');
        var authority = pathIndex < 0 ? afterScheme.ToString() : afterScheme[..pathIndex].ToString();
        if (authority.Length == 0)
        {
            throw new HttpWireException("The request URL does not have an HTTP authority.");
        }

        var originTarget = pathIndex < 0 ? "/" : afterScheme[pathIndex..].ToString();
        if (originTarget.StartsWith('?'))
        {
            originTarget = "/" + originTarget;
        }

        var replacementHost = string.Equals(Wire.Values("Host").SingleOrDefault(), authority, StringComparison.Ordinal)
            ? null
            : authority;
        return (uri, originTarget, replacementHost);
    }
}
