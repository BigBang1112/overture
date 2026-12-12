using System.IO.Pipelines;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using Overture.Contracts.Captures;
using Overture.Contracts.Ipc.Worker;
using Overture.Contracts.Rules;
using Overture.Proxy.Capture;
using Overture.Proxy.Rules;
using Overture.Proxy.Transport;
using Overture.Proxy.Tunnels;

namespace Overture.Proxy.Http;

internal sealed class HttpForwarder(
    CaptureOutbox outbox, ProxyEndpoints endpoints, InspectionPolicy inspection, RuleHost rules, ILogger logger)
{
    public const string UpgradedNote =
        "The connection switched protocols. Overture relays the upgraded traffic without inspecting it.";

    private readonly ConnectTunnel _connect = new(outbox, inspection, logger, endpoints);

    public async Task ServeAsync(HttpConnection client, InspectedTunnel? tunnel, CancellationToken cancellationToken)
    {
        UpstreamConnection? upstream = null;
        try
        {
            while (await ReadRequestAsync(client, cancellationToken) is { } request)
            {
                if (request.Method == "CONNECT" && tunnel is null)
                {
                    if (upstream is not null)
                    {
                        await upstream.DisposeAsync();
                        upstream = null;
                    }

                    await _connect.HandleAsync(client, request, this, cancellationToken);
                    return;
                }

                var capture = outbox.IsRecording
                    ? new ExchangeCapture(outbox, CaptureKind.Http, request.Method,
                        DisplayUrl(request.Target, tunnel), client.ClientProcess)
                    {
                        RequestHeaders = request.Wire.CaptureHeaders(),
                        IsInspected = tunnel is not null,
                        ClientTls = tunnel?.ClientTls
                    }
                    : null;

                Uri address;
                string target;
                string? host;
                try
                {
                    (address, target, host) = request.Resolve(tunnel);
                }
                catch (HttpWireException exception)
                {
                    await HttpErrorResponse.WriteAsync(client.Stream, capture, 400, exception.Message, cancellationToken);
                    return;
                }

                if (endpoints.TargetsProxy(address))
                {
                    await HttpErrorResponse.WriteAsync(
                        client.Stream, capture, 508, "The request targets the proxy itself.", cancellationToken);
                    return;
                }

                byte[]? requestBody = null;
                if (rules.HasRequestRule)
                {
                    try
                    {
                        requestBody = OffersRequestBody(request.Wire)
                            ? await BufferBodyAsync(client.Input, request.Wire.ContentLength ?? 0, cancellationToken)
                            : null;
                    }
                    catch (IOException exception) when (exception is HttpWireException or EndOfStreamException)
                    {
                        await HttpErrorResponse.WriteAsync(client.Stream, capture, 400,
                            "The request body ended before its declared length.", cancellationToken);
                        return;
                    }

                    var result = await rules.RunRequestRuleAsync(
                        new RuleRequest(request.Method, address.AbsoluteUri, request.Wire.CaptureHeaders(), requestBody),
                        cancellationToken);
                    if (result is not null)
                    {
                        (var wire, requestBody, var run) = ApplyRule(request.Wire, requestBody, result, "request");
                        request = request with { Wire = wire };
                        if (capture is not null)
                        {
                            capture.RequestRule = run;
                            capture.RequestHeaders = wire.CaptureHeaders();
                        }
                    }
                }

                capture?.Publish(CaptureState.InProgress);
                try
                {
                    if (upstream is not null && !upstream.CanReuseFor(address))
                    {
                        await upstream.DisposeAsync();
                        upstream = null;
                    }

                    if (upstream is null)
                    {
                        // The connection stays open across exchanges and is disposed in the enclosing finally.
#pragma warning disable CA2000
                        upstream = await UpstreamConnector.OpenAsync(address, tunnel, capture, cancellationToken);
#pragma warning restore CA2000
                    }
                    else if (capture is not null)
                    {
                        capture.ConnectionReused = true;
                        capture.UpstreamTls = upstream.Tls;
                    }
                }
                catch (SocketException exception)
                {
                    await HttpErrorResponse.WriteAsync(client.Stream, capture, 502,
                        FailureDescriptions.DescribeConnection(exception.SocketErrorCode), cancellationToken);
                    return;
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    await HttpErrorResponse.WriteAsync(
                        client.Stream, capture, 504, "Connecting to the server timed out.", cancellationToken);
                    return;
                }
                catch (Exception exception) when (exception is AuthenticationException or IOException)
                {
                    var failure = exception is HttpWireException
                        ? exception.Message
                        : "The TLS handshake with the server failed.";
                    await HttpErrorResponse.WriteAsync(client.Stream, capture, 502, failure, cancellationToken);
                    return;
                }

                if (endpoints.TargetsProxy(upstream.Transport.Socket))
                {
                    await HttpErrorResponse.WriteAsync(
                        client.Stream, capture, 508, "The request targets the proxy itself.", cancellationToken);
                    return;
                }

                var replaceLine = tunnel is null
                    ? Encoding.ASCII.GetBytes($"{request.Method} {target} {request.Version}\r\n")
                    : null;
                if (!await ExchangeAsync(
                    client, upstream.Transport, request, requestBody, address.AbsoluteUri, replaceLine, host, capture,
                    cancellationToken))
                {
                    return;
                }
            }
        }
        finally
        {
            if (upstream is not null)
            {
                await upstream.DisposeAsync();
            }
        }
    }

    private static string DisplayUrl(string target, InspectedTunnel? tunnel)
    {
        if (tunnel is not null)
        {
            return $"https://{tunnel.Authority}{target}";
        }

        return Uri.TryCreate(target, UriKind.Absolute, out var address) ? address.AbsoluteUri : target;
    }

    /// <summary>Whether rules get the request body: one with a Content-Length within the limit, or none at all.</summary>
    private static bool OffersRequestBody(HttpWireHead wire)
    {
        // A client that expects 100 Continue waits before sending the body, so buffering it would stall the request.
        return !wire.IsChunked && wire.ContentLength is null or <= RuleLimits.MaxBodyLength && !wire.Values("Expect").Any();
    }

    /// <summary>Whether rules get the response body, by the same measure as request bodies.</summary>
    private static bool OffersResponseBody(string method, HttpResponseHead response, long? length)
    {
        return method != "HEAD" && response.StatusCode is not (204 or 304) && !response.Wire.IsChunked &&
            length is <= RuleLimits.MaxBodyLength;
    }

    private static async Task<byte[]> BufferBodyAsync(PipeReader input, long length, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream((int)length);
        await HttpPipe.CopyAsync(input, buffer, length, null, null, cancellationToken);
        return buffer.ToArray();
    }

    private static async Task WriteBodyAsync(
        Stream output, byte[] body, BodyRecorder? recording, CancellationToken cancellationToken)
    {
        if (body.Length > 0)
        {
            await output.WriteAsync(body, cancellationToken);
            await output.FlushAsync(cancellationToken);
            recording?.Record(body);
        }

        recording?.Complete();
    }

    /// <summary>Applies a rule's edits and body, or keeps the original message if they can't all apply.</summary>
    /// <param name="body">The buffered original body, or <see langword="null"/> if rules were not offered it.</param>
    private static (HttpWireHead Wire, byte[]? Body, CapturedRuleRun Run) ApplyRule(
        HttpWireHead wire, byte[]? body, RuleResult result, string message)
    {
        var run = result.Run with { BodyOffered = body is not null };
        if (run.Outcome != RuleOutcome.Applied || (run.Edits.Count == 0 && result.Body is null))
        {
            return (wire, body, run);
        }

        try
        {
            if (result.Body is not null && body is null)
            {
                throw new HttpWireException("The rule replaced a body that Overture did not offer to it.");
            }

            if (result.Body?.Length > RuleLimits.MaxBodyLength)
            {
                throw new HttpWireException($"The replacement body exceeds {RuleLimits.MaxBodyLength / 1024} KB.");
            }

            var edited = wire.WithEdits(run.Edits, result.Body?.Length);
            return (edited, result.Body ?? body, run with { ReplacedBodyLength = result.Body?.Length });
        }
        catch (HttpWireException exception)
        {
            return (wire, body, run with
            {
                Outcome = RuleOutcome.InvalidEdit,
                Error = $"{exception.Message} None of the rule's changes were applied, and the original {message} was forwarded."
            });
        }
    }

    private async Task<HttpRequestHead?> ReadRequestAsync(HttpConnection client, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            var wire = await HttpWireHead.ReadAsync(client.Input, timeout.Token);
            return wire is null ? null : HttpRequestHead.Parse(wire);
        }
        catch (HttpWireException exception)
        {
            if (outbox.IsRecording)
            {
                var capture = new ExchangeCapture(
                    outbox, CaptureKind.Http, "—", "(request rejected before forwarding)", client.ClientProcess)
                {
                    StatusCode = 400
                };
                HttpErrorResponse.Fail(capture,
                    $"Overture could not read this request, so it answered 400 without forwarding it. The HTTP parser reported: {exception.Message}");
            }

            await HttpErrorResponse.WriteAsync(client.Stream, null, 400, "The HTTP request was malformed.", cancellationToken);
            return null;
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException)
        {
            return null;
        }
    }

    private static async Task<HttpResponseHead> ReadResponseAsync(
        HttpConnection upstream, HttpConnection client, CancellationToken cancellationToken)
    {
        for (var interim = 0; interim < 16; interim++)
        {
            var wire = await HttpWireHead.ReadAsync(upstream.Input, cancellationToken)
                ?? throw new HttpWireException("The server closed the connection before sending a response.");
            var response = HttpResponseHead.Parse(wire);
            if (response.StatusCode is 101 or >= 200)
            {
                return response;
            }

            await wire.WriteAsync(client.Stream, null, null, request: false, cancellationToken);
        }

        throw new HttpWireException("The server sent too many informational responses.");
    }

    private static async Task WatchResponseClientAsync(Socket socket, CancellationTokenSource exchange)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            var quietTicks = 0;
            while (await timer.WaitForNextTickAsync(exchange.Token))
            {
                // A FIN can be a half-close; give any outstanding response time to drain.
                quietTicks = socket.Poll(0, SelectMode.SelectRead) && socket.Available == 0 ? quietTicks + 1 : 0;
                if (quietTicks == 4)
                {
                    await exchange.CancelAsync();
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (exchange.IsCancellationRequested)
        {
        }
        catch (SocketException)
        {
            await exchange.CancelAsync();
        }
    }

    /// <param name="requestBody">The request body, when rules buffered it; otherwise it streams from the client.</param>
    private async Task<bool> ExchangeAsync(
        HttpConnection client, HttpConnection upstream, HttpRequestHead request, byte[]? requestBody, string url,
        byte[]? startLine, string? host, ExchangeCapture? capture, CancellationToken cancellationToken)
    {
        using var exchange = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task? upload = null;
        Task<HttpResponseHead>? reading = null;
        var watch = WatchResponseClientAsync(client.Socket, exchange);
        var responseStarted = false;
        try
        {
            await request.Wire.WriteAsync(upstream.Stream, startLine, host, request: true, exchange.Token);
            long? length = request.Wire.IsChunked ? null : request.Wire.ContentLength ?? 0L;
            var hasUpload = length != 0;
            if (capture is not null)
            {
                capture.HasRequestBody = hasUpload;
            }

            // Reading while the upload is active handles 100 Continue and early final responses without a deadlock.
            upload = requestBody is not null
                ? WriteBodyAsync(upstream.Stream, requestBody, capture?.RequestBody, exchange.Token)
                : hasUpload
                    ? HttpWireBody.CopyAsync(request.Wire, client.Input, upstream.Stream, length, capture?.RequestBody, exchange.Token)
                    : Task.CompletedTask;
            reading = ReadResponseAsync(upstream, client, exchange.Token);
            if (await Task.WhenAny(upload, reading) == upload)
            {
                try
                {
                    await upload;
                }
                catch (IOException exception) when (exception is HttpWireException or EndOfStreamException)
                {
                    await exchange.CancelAsync();
                    await ((Task)reading).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    await HttpErrorResponse.WriteAsync(client.Stream, capture, 400, exception.Message, cancellationToken);
                    return false;
                }
            }

            var response = await reading;
            var switching = response.StatusCode == 101;
            if (switching && (!request.Wire.RequestsUpgrade || !response.Wire.RequestsUpgrade || !upload.IsCompletedSuccessfully))
            {
                throw new HttpWireException("The upstream server attempted an unexpected protocol switch.");
            }

            capture?.MarkFirstByte();
            var responseLength = response.BodyLength(request.Method);
            byte[]? responseBody = null;
            if (!switching && rules.HasResponseRule)
            {
                responseBody = OffersResponseBody(request.Method, response, responseLength)
                    ? await BufferBodyAsync(upstream.Input, responseLength!.Value, exchange.Token)
                    : null;
                var result = await rules.RunResponseRuleAsync(
                    new RuleResponse(request.Method, url, response.StatusCode, response.Wire.CaptureHeaders(), responseBody),
                    exchange.Token);
                if (result is not null)
                {
                    (var wire, responseBody, var run) = ApplyRule(response.Wire, responseBody, result, "response");
                    response = response with { Wire = wire };
                    responseLength = response.BodyLength(request.Method);
                    if (capture is not null)
                    {
                        capture.ResponseRule = run;
                    }
                }
            }

            if (capture is not null)
            {
                capture.StatusCode = response.StatusCode;
                capture.ResponseHeaders = response.Wire.CaptureHeaders();
                capture.HasResponseBody = !switching;
                capture.Note = switching ? UpgradedNote : null;
                capture.Publish(CaptureState.InProgress);
            }

            responseStarted = true;
            await response.Wire.WriteAsync(client.Stream, null, null, request: false, exchange.Token);
            if (switching)
            {
                await ByteRelay.RunAsync(client, upstream, capture, allowHalfClose: false, exchange.Token);
                return false;
            }

            if (responseBody is not null)
            {
                await WriteBodyAsync(client.Stream, responseBody, capture?.ResponseBody, exchange.Token);
            }
            else
            {
                await HttpWireBody.CopyAsync(
                    response.Wire, upstream.Input, client.Stream, responseLength, capture?.ResponseBody, exchange.Token);
            }

            if (capture is not null)
            {
                capture.MarkDownloaded();
                capture.Publish(CaptureState.Completed);
            }

            return upload.IsCompletedSuccessfully && !request.Wire.ClosesConnection(request.Version) &&
                !response.Wire.ClosesConnection(response.Version) && (responseLength is not null || response.Wire.IsChunked);
        }
        catch (OperationCanceledException) when (exchange.IsCancellationRequested)
        {
            HttpErrorResponse.Fail(capture, "The client closed the connection before the response finished.");
        }
        catch (IOException exception)
        {
            if (responseStarted)
            {
                var failure = exception is HttpWireException or EndOfStreamException
                    ? "The server closed the connection or sent an invalid response body."
                    : "The connection closed before the response finished.";
                HttpErrorResponse.Fail(capture, failure);
            }
            else
            {
                await HttpErrorResponse.WriteAsync(client.Stream, capture, 502,
                    exception is HttpWireException ? exception.Message : "The server closed the connection before responding.", cancellationToken);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ProxyLog.ForwardingFailed(logger, exception.GetType().FullName);
            const string failure = "The proxy failed to forward the request.";
            if (responseStarted)
            {
                HttpErrorResponse.Fail(capture, failure);
            }
            else
            {
                await HttpErrorResponse.WriteAsync(client.Stream, capture, 502, failure, cancellationToken);
            }
        }
        finally
        {
            await exchange.CancelAsync();
            if (upload is not null && reading is not null)
            {
                await Task.WhenAll(upload, reading).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }

            await watch;
        }

        return false;
    }
}
