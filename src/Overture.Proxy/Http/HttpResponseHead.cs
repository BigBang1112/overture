using System.Globalization;
using System.Text;

namespace Overture.Proxy.Http;

internal sealed record HttpResponseHead(HttpWireHead Wire, string Version, int StatusCode)
{
    public static HttpResponseHead Parse(HttpWireHead wire)
    {
        var parts = wire.StartLine.Split(' ', 3);
        if (parts.Length < 2 || parts[0] is not ("HTTP/1.0" or "HTTP/1.1") ||
            parts[1].Length != 3 ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var statusCode) ||
            statusCode is < 100 or > 599 ||
            (parts.Length == 3 && HttpWireHeader.HasInvalidValueBytes(Encoding.Latin1.GetBytes(parts[2]))))
        {
            throw new HttpWireException("Invalid HTTP response status line.");
        }

        return new HttpResponseHead(wire, parts[0], statusCode);
    }

    public long? BodyLength(string method)
    {
        return method == "HEAD" || StatusCode is < 200 or 204 or 304 ? 0 : Wire.ContentLength;
    }
}
