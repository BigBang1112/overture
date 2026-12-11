using System.Threading.Channels;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Primitives;
using Overture.Contracts;

namespace Overture.Proxy;

internal sealed class HttpForwarder(HttpMessageInvoker upstream, ChannelWriter<CapturedExchange> captures)
{
    private const int MaxCapturedUrlLength = 4096;
    private static readonly string[] HopByHopHeaders =
    [
        "Connection",
        "Keep-Alive",
        "Proxy-Authenticate",
        "Proxy-Authorization",
        "Proxy-Connection",
        "TE",
        "Trailer",
        "Transfer-Encoding",
        "Upgrade"
    ];

    public async Task ForwardAsync(HttpContext context)
    {
        var request = context.Request;
        var response = context.Response;
        if (!HttpMethods.IsGet(request.Method) ||
            context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
        {
            response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            response.Headers.Allow = HttpMethods.Get;
            return;
        }

        var target = context.Features.Get<IHttpRequestFeature>()?.RawTarget;
        if (!Uri.TryCreate(target, UriKind.Absolute, out var address) ||
            address.Scheme != Uri.UriSchemeHttp ||
            address.UserInfo.Length != 0 ||
            address.Fragment.Length != 0)
        {
            response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        using var outgoing = new HttpRequestMessage(HttpMethod.Get, address);
        var excludedRequestHeaders = GetExcludedHeaders(request.Headers.Connection);
        excludedRequestHeaders.Add("Host");

        foreach (var header in request.Headers)
        {
            if (!excludedRequestHeaders.Contains(header.Key))
            {
                outgoing.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
            }
        }

        try
        {
            using var incoming = await upstream.SendAsync(outgoing, context.RequestAborted);
            var excludedResponseHeaders = GetExcludedHeaders(incoming.Headers.Connection);
            response.StatusCode = (int)incoming.StatusCode;

            foreach (var header in incoming.Headers.Concat(incoming.Content.Headers))
            {
                if (!excludedResponseHeaders.Contains(header.Key))
                {
                    response.Headers[header.Key] = new StringValues(header.Value.ToArray());
                }
            }

            await incoming.Content.CopyToAsync(response.Body, context.RequestAborted);
        }
        catch (HttpRequestException)
        {
            if (response.HasStarted)
            {
                context.Abort();
                return;
            }

            response.Clear();
            response.StatusCode = StatusCodes.Status502BadGateway;
        }

        var url = address.AbsoluteUri;
        if (url.Length > MaxCapturedUrlLength)
        {
            url = string.Concat(url.AsSpan(0, MaxCapturedUrlLength - 1), "…");
        }

        captures.TryWrite(new CapturedExchange(request.Method, url, response.StatusCode));
    }

    private static HashSet<string> GetExcludedHeaders(IEnumerable<string?> connectionValues)
    {
        var names = new HashSet<string>(HopByHopHeaders, StringComparer.OrdinalIgnoreCase);

        foreach (var value in connectionValues)
        {
            if (value is not null)
            {
                names.UnionWith(value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }
        }

        return names;
    }
}
