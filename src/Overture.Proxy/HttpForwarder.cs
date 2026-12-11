using System.Buffers;
using System.Net;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Primitives;
using Overture.Contracts;

namespace Overture.Proxy;

internal sealed class HttpForwarder(
    HttpMessageInvoker upstream,
    CaptureOutbox outbox,
    ProxyEndpoints endpoints,
    ILogger<HttpForwarder> logger)
{
    private const int CopyBufferSize = 16 * 1024;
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
        var target = context.Features.Get<IHttpRequestFeature>()?.RawTarget ?? string.Empty;
        var capture = outbox.IsRecording
            ? new ExchangeCapture(outbox, CaptureKind.Http, request.Method, target)
            {
                RequestHeaders = ExchangeCapture.CopyHeaders(request.Headers)
            }
            : null;

        if (Reject(request.Method, target) is { } rejection)
        {
            await RespondWithErrorAsync(context, capture, rejection.StatusCode, rejection.Message);
            return;
        }

        capture?.Publish(CaptureState.InProgress);
        try
        {
            await ForwardCoreAsync(context, new Uri(target), capture);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Unexpected: record the type only, since messages can contain captured URLs.
            ProxyLog.ForwardingFailed(logger, exception.GetType().FullName);
            if (!context.Response.HasStarted)
            {
                await RespondWithErrorAsync(
                    context, capture, StatusCodes.Status502BadGateway, "The proxy failed to forward the request.");
            }
            else
            {
                context.Abort();
                Fail(capture, "The proxy failed while forwarding the response.");
            }
        }
    }

    private static (int StatusCode, string Message)? Reject(string method, string target)
    {
        if (HttpMethods.IsConnect(method))
        {
            return (StatusCodes.Status400BadRequest,
                "Send CONNECT as the first request on a new connection to the proxy.");
        }

        if (!Uri.TryCreate(target, UriKind.Absolute, out var address) ||
            (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps))
        {
            return (StatusCodes.Status400BadRequest,
                "Overture is a forward proxy. Configure your client to use it as an HTTP proxy instead of " +
                "sending requests to it directly.");
        }

        if (address.Scheme == Uri.UriSchemeHttps)
        {
            return (StatusCodes.Status400BadRequest,
                "Send HTTPS requests through the proxy with CONNECT, which clients do when this address is " +
                "configured as their proxy.");
        }

        if (address.UserInfo.Length != 0 || address.Fragment.Length != 0)
        {
            return (StatusCodes.Status400BadRequest,
                "The request URL must not contain credentials or a fragment.");
        }

        return null;
    }

    private static void Fail(ExchangeCapture? capture, string failure)
    {
        if (capture is null)
        {
            return;
        }

        capture.Failure = failure;
        capture.Publish(CaptureState.Failed);
    }

    private static async Task RespondWithErrorAsync(
        HttpContext context, ExchangeCapture? capture, int statusCode, string message)
    {
        var response = context.Response;
        response.Clear();
        response.StatusCode = statusCode;
        response.ContentType = "text/plain; charset=utf-8";
        if (capture is not null)
        {
            capture.StatusCode = statusCode;
            capture.ResponseHeaders = ExchangeCapture.CopyHeaders(response.Headers);
        }

        Fail(capture, message);
        try
        {
            await response.WriteAsync(message + "\n", context.RequestAborted);
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException)
        {
            // The client is gone; the capture already records the failure.
        }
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

    private async Task ForwardCoreAsync(HttpContext context, Uri address, ExchangeCapture? capture)
    {
        var request = context.Request;
        var response = context.Response;
        var aborted = context.RequestAborted;

        if (address.IsLoopback && address.Port == endpoints.ProxyPort)
        {
            await RespondWithErrorAsync(
                context, capture, StatusCodes.Status508LoopDetected, "The request targets the proxy itself.");
            return;
        }

        using var outgoing = new HttpRequestMessage(new HttpMethod(request.Method), address)
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionOrLower
        };
        var connection = new UpstreamConnection();
        outgoing.Options.Set(UpstreamConnection.Key, connection);

        var hasBody = context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true;
        using var recordedBody = hasBody && capture is not null
            ? new RecordingReadStream(request.Body, capture.RequestBody)
            : null;
        if (hasBody)
        {
            if (capture is not null)
            {
                capture.HasRequestBody = true;
            }

            outgoing.Content = new StreamContent(recordedBody ?? request.Body, CopyBufferSize);
        }

        var excludedRequestHeaders = GetExcludedHeaders(request.Headers.Connection);
        excludedRequestHeaders.Add("Host");
        excludedRequestHeaders.Add("Expect");
        foreach (var header in request.Headers)
        {
            if (!excludedRequestHeaders.Contains(header.Key) &&
                !outgoing.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray()))
            {
                outgoing.Content?.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
            }
        }

        HttpResponseMessage incoming;
        try
        {
            incoming = await upstream.SendAsync(outgoing, aborted);
        }
        catch (OperationCanceledException) when (aborted.IsCancellationRequested)
        {
            Fail(capture, "The client closed the connection before the server responded.");
            return;
        }
        catch (OperationCanceledException)
        {
            await RespondWithErrorAsync(
                context, capture, StatusCodes.Status504GatewayTimeout, "Connecting to the server timed out.");
            return;
        }
        catch (HttpRequestException exception)
        {
            RecordConnection(capture, connection);
            await RespondWithErrorAsync(
                context, capture, StatusCodes.Status502BadGateway, FailureDescriptions.Describe(exception));
            return;
        }

        using (incoming)
        {
            capture?.MarkFirstByte();
            RecordConnection(capture, connection);

            var excludedResponseHeaders = GetExcludedHeaders(incoming.Headers.Connection);
            response.StatusCode = (int)incoming.StatusCode;
            foreach (var header in incoming.Headers.Concat(incoming.Content.Headers))
            {
                if (!excludedResponseHeaders.Contains(header.Key))
                {
                    response.Headers[header.Key] = new StringValues(header.Value.ToArray());
                }
            }

            if (capture is not null)
            {
                capture.StatusCode = response.StatusCode;
                capture.ResponseHeaders = ExchangeCapture.CopyHeaders(incoming.Headers.Concat(incoming.Content.Headers));
                capture.HasResponseBody = true;
                capture.Publish(CaptureState.InProgress);
            }

            try
            {
                await response.StartAsync(aborted);
            }
            catch (InvalidOperationException)
            {
                // Kestrel rejects some upstream headers, such as values with control characters.
                await RespondWithErrorAsync(
                    context, capture, StatusCodes.Status502BadGateway,
                    "The server's response headers could not be forwarded.");
                return;
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException)
            {
                Fail(capture, "The client closed the connection before the response was sent.");
                return;
            }

            await CopyResponseAsync(context, incoming, capture);
        }
    }

    private static void RecordConnection(ExchangeCapture? capture, UpstreamConnection connection)
    {
        if (capture is null)
        {
            return;
        }

        capture.ConnectTime = connection.ConnectTime;
        capture.ConnectionReused = connection.ConnectTime is null;
    }

    private static async Task CopyResponseAsync(HttpContext context, HttpResponseMessage incoming, ExchangeCapture? capture)
    {
        var aborted = context.RequestAborted;
        var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        try
        {
            await using var source = await incoming.Content.ReadAsStreamAsync(aborted);
            while (true)
            {
                int read;
                try
                {
                    read = await source.ReadAsync(buffer, aborted);
                }
                catch (Exception exception) when (exception is IOException or HttpRequestException && !aborted.IsCancellationRequested)
                {
                    context.Abort();
                    Fail(capture, "The server closed the connection before the response finished.");
                    return;
                }

                if (read == 0)
                {
                    break;
                }

                capture?.ResponseBody.Record(buffer.AsSpan(0, read));
                await context.Response.Body.WriteAsync(buffer.AsMemory(0, read), aborted);
            }

            await context.Response.CompleteAsync();
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException)
        {
            Fail(capture, "The client closed the connection before the response finished.");
            return;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        if (capture is not null)
        {
            capture.ResponseBody.Complete();
            capture.MarkDownloaded();
            capture.Publish(CaptureState.Completed);
        }
    }
}
