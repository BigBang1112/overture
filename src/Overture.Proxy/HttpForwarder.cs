using System.Buffers;
using System.Net;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Connections.Features;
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
    public const string UpgradedNote =
        "The connection switched protocols. Overture relays the upgraded traffic without inspecting it.";

    public const string SchemeCaseNote =
        "The client wrote the URL scheme in uppercase, such as HTTP://, which the HTTP parser does not accept. " +
        "Schemes are case-insensitive, so Overture lowercased it to read the request.";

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
        var items = context.Features.Get<IConnectionItemsFeature>()?.Items;
        var tunnel = items?.TryGetValue(InspectedTunnel.ItemKey, out var item) == true ? item as InspectedTunnel : null;
        var normalized = items?.ContainsKey(SchemeCaseNormalizer.ItemKey) == true;

        var capture = outbox.IsRecording
            ? new ExchangeCapture(
                outbox, CaptureKind.Http, request.Method, tunnel is null ? target : $"https://{tunnel.Authority}{target}")
            {
                RequestHeaders = ExchangeCapture.CopyHeaders(request.Headers),
                IsInspected = tunnel is not null,
                ClientTls = tunnel?.ClientTls,
                Note = normalized ? SchemeCaseNote : null
            }
            : null;

        var resolved = tunnel is null ? ResolveProxyTarget(request.Method, target) : ResolveTunnelTarget(tunnel, target);
        if (resolved.Error is { } rejection)
        {
            await RespondWithErrorAsync(context, capture, rejection.StatusCode, rejection.Message);
            return;
        }

        capture?.Publish(CaptureState.InProgress);
        try
        {
            await ForwardCoreAsync(context, resolved.Address!, tunnel, capture);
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

    private static (Uri? Address, (int StatusCode, string Message)? Error) ResolveProxyTarget(string method, string target)
    {
        if (HttpMethods.IsConnect(method))
        {
            return (null, (StatusCodes.Status400BadRequest,
                "Send CONNECT as the first request on a new connection to the proxy."));
        }

        if (!Uri.TryCreate(target, UriKind.Absolute, out var address) ||
            (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps))
        {
            return (null, (StatusCodes.Status400BadRequest,
                "Overture is a forward proxy. Configure your client to use it as an HTTP proxy instead of " +
                "sending requests to it directly."));
        }

        if (address.Scheme == Uri.UriSchemeHttps)
        {
            return (null, (StatusCodes.Status400BadRequest,
                "Send HTTPS requests through the proxy with CONNECT, which clients do when this address is " +
                "configured as their proxy."));
        }

        if (address.UserInfo.Length != 0 || address.Fragment.Length != 0)
        {
            return (null, (StatusCodes.Status400BadRequest,
                "The request URL must not contain credentials or a fragment."));
        }

        return (address, null);
    }

    private static (Uri? Address, (int StatusCode, string Message)? Error) ResolveTunnelTarget(
        InspectedTunnel tunnel, string target)
    {
        if (!target.StartsWith('/') || !tunnel.TryCreateTransportUri(target, out var address))
        {
            return (null, (StatusCodes.Status400BadRequest,
                "Requests inside an HTTPS tunnel must target a path on the tunnel's host."));
        }

        return (address, null);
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

    private static void RecordConnection(ExchangeCapture? capture, UpstreamConnection connection, InspectedTunnel? tunnel)
    {
        if (capture is null)
        {
            return;
        }

        capture.ConnectTime = connection.ConnectTime;
        capture.TlsTime = connection.TlsTime;
        capture.ConnectionReused = connection.ConnectTime is null && connection.TlsFailure is null;
        capture.UpstreamTls = connection.Tls ?? (capture.ConnectionReused ? tunnel?.UpstreamTls : null);
    }

    private static async Task CopyCountingAsync(
        Stream source, Stream destination, StrongBox<long> count, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        try
        {
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                await destination.FlushAsync(cancellationToken);
                count.Value += read;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Relays an upgraded connection, such as a WebSocket, byte for byte in both directions.</summary>
    private static async Task RelayUpgradeAsync(
        HttpContext context, HttpResponseMessage incoming, IHttpUpgradeFeature upgrade, ExchangeCapture? capture)
    {
        var sent = new StrongBox<long>();
        var received = new StrongBox<long>();
        try
        {
            await using var server = await incoming.Content.ReadAsStreamAsync(context.RequestAborted);
            await using var client = await upgrade.UpgradeAsync();
            using var relay = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
            var toServer = CopyCountingAsync(client, server, sent, relay.Token);
            var toClient = CopyCountingAsync(server, client, received, relay.Token);

            // Either side closing ends the upgraded connection.
            await Task.WhenAny(toServer, toClient);
            await relay.CancelAsync();
            await Task.WhenAll(toServer, toClient).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException)
        {
            // Upgraded connections usually end by one side going away.
        }
        finally
        {
            if (capture is not null)
            {
                capture.BytesSent = sent.Value;
                capture.BytesReceived = received.Value;
                capture.MarkDownloaded();
                capture.Publish(CaptureState.Completed);
            }
        }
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

    private async Task ForwardCoreAsync(HttpContext context, Uri address, InspectedTunnel? tunnel, ExchangeCapture? capture)
    {
        var request = context.Request;
        var response = context.Response;
        var aborted = context.RequestAborted;

        if (tunnel is null && address.IsLoopback && address.Port == endpoints.ProxyPort)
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

        if (tunnel is not null && !StringValues.IsNullOrEmpty(request.Headers.Host))
        {
            // The handler addresses the tunnel's host and port; keep the Host the client asked for.
            outgoing.Headers.Host = request.Headers.Host.ToString();
        }

        var upgrade = context.Features.Get<IHttpUpgradeFeature>();
        var upgrading = upgrade?.IsUpgradableRequest == true;
        if (upgrading)
        {
            outgoing.Headers.Connection.Add("Upgrade");
            outgoing.Headers.TryAddWithoutValidation("Upgrade", request.Headers.Upgrade.ToArray());
        }

        HttpResponseMessage incoming;
        try
        {
            incoming = await (tunnel?.Invoker ?? upstream).SendAsync(outgoing, aborted);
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
            RecordConnection(capture, connection, tunnel);
            await RespondWithErrorAsync(
                context, capture, StatusCodes.Status502BadGateway,
                connection.TlsFailure ?? FailureDescriptions.Describe(exception));
            return;
        }

        using (incoming)
        {
            capture?.MarkFirstByte();
            RecordConnection(capture, connection, tunnel);

            var switching = upgrading && incoming.StatusCode == HttpStatusCode.SwitchingProtocols;
            var excludedResponseHeaders = GetExcludedHeaders(incoming.Headers.Connection);
            response.StatusCode = (int)incoming.StatusCode;
            foreach (var header in incoming.Headers.Concat(incoming.Content.Headers))
            {
                if (!excludedResponseHeaders.Contains(header.Key))
                {
                    response.Headers[header.Key] = new StringValues(header.Value.ToArray());
                }
            }

            if (switching && incoming.Headers.TryGetValues("Upgrade", out var protocols))
            {
                response.Headers.Upgrade = new StringValues(protocols.ToArray());
            }

            if (capture is not null)
            {
                capture.StatusCode = response.StatusCode;
                capture.ResponseHeaders = ExchangeCapture.CopyHeaders(incoming.Headers.Concat(incoming.Content.Headers));
                capture.HasResponseBody = !switching;
                if (switching)
                {
                    capture.Note = UpgradedNote;
                }
                capture.Publish(CaptureState.InProgress);
            }

            if (switching)
            {
                await RelayUpgradeAsync(context, incoming, upgrade!, capture);
                return;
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
}
