using System.IO.Pipelines;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using Overture.Contracts.Captures;
using Overture.Contracts.Ipc.Worker;
using Overture.Contracts.Rules;
using Overture.Proxy.Capture;
using Overture.Proxy.Rules;
using Overture.Proxy.Throttling;
using Overture.Proxy.Transport;
using Overture.Proxy.Tunnels;

namespace Overture.Proxy.Http;

internal sealed class HttpForwarder(
    CaptureOutbox outbox, ProxyEndpoints endpoints, InspectionPolicy inspection, RuleHost rules,
    ThrottlePolicy throttling, ILogger logger)
{
    public const string UpgradedNote =
        "The connection switched protocols. Overture relays the upgraded traffic without inspecting it.";

    public const string AnsweredNote =
        "The request rule answered this request itself, so it was not sent to the server.";

    /// <summary>How long a client connection may wait for its next request before the proxy closes it.</summary>
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(45);

    private readonly ConnectTunnel _connect = new(outbox, inspection, throttling, logger, endpoints);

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

                var capture = Records(client)
                    ? new ExchangeCapture(outbox, CaptureKind.Http, request.Method,
                        DisplayUrl(request.Target, tunnel), client.ClientProcess)
                    {
                        RequestHeaders = request.Wire.CaptureHeaders(),
                        IsInspected = tunnel?.ClientTls is not null,
                        ClientTls = tunnel?.ClientTls,
                        ResendId = client.ResendId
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

                var throttle = throttling.For(address.IdnHost);
                if (capture is not null)
                {
                    capture.Throttle = throttle?.Captured;
                }

                var requestRule = rules.HasRequestRule;
                var requestLimit = rules.BodyLimit;
                RuleBody? offered;
                try
                {
                    offered = requestRule && OffersRequestBody(request.Wire, requestLimit)
                        ? await OfferBodyAsync(client.Input, request.Wire.ContentLength ?? 0, requestLimit, cancellationToken)
                        : null;
                }
                catch (IOException exception) when (exception is HttpWireException or EndOfStreamException)
                {
                    await HttpErrorResponse.WriteAsync(client.Stream, capture, 400,
                        "The request body ended before its declared length.", cancellationToken);
                    return;
                }

                using var requestBody = offered;
                if (requestRule)
                {
                    // The limit goes even when the body isn't offered, since it also bounds an answer's body.
                    var result = await rules.RunRequestRuleAsync(
                        new RuleRequest(request.Method, address.AbsoluteUri, request.Wire.CaptureHeaders(),
                            requestBody?.InlineOriginal, requestBody?.OriginalPath, requestLimit),
                        cancellationToken);
                    if (result?.Answer is not null)
                    {
                        using var answerFile = result.File;
                        var (edited, run) = PrepareAnswer(request.Wire, requestBody, requestLimit, result);
                        if (capture is not null)
                        {
                            capture.RequestRule = run;
                            capture.RequestHeaders = (edited ?? request.Wire).CaptureHeaders();
                        }

                        if (edited is not null)
                        {
                            if (!await AnswerAsync(client, request, requestBody, result.Answer, result.Body, answerFile,
                                capture, throttle, cancellationToken))
                            {
                                return;
                            }

                            continue;
                        }
                    }
                    else if (result is not null)
                    {
                        (var wire, var run) = ApplyRule(request.Wire, requestBody, requestLimit, result, "request");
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
                    throttle, cancellationToken))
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

    /// <summary>Whether to capture the connection's exchanges: always for requests the user asked to resend.</summary>
    private bool Records(HttpConnection client)
    {
        return outbox.IsRecording || client.ResendId is not null;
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
    private static bool OffersRequestBody(HttpWireHead wire, int limit)
    {
        // A client that expects 100 Continue waits before sending the body, so buffering it would stall the request.
        return !wire.IsChunked && (wire.ContentLength is null || wire.ContentLength <= limit) && !wire.Values("Expect").Any();
    }

    /// <summary>Whether rules get the response body, by the same measure as request bodies.</summary>
    private static bool OffersResponseBody(string method, HttpResponseHead response, long? length, int limit)
    {
        return method != "HEAD" && response.StatusCode is not (204 or 304) && !response.Wire.IsChunked &&
            length <= limit;
    }

    /// <summary>
    /// Applies a rule's edits and body, or keeps the original message if they can't all apply. The body, if any, is
    /// replaced only when everything applies; a replacement file that isn't used is deleted.
    /// </summary>
    /// <param name="body">The buffered original body, or <see langword="null"/> if rules were not offered it.</param>
    /// <param name="limit">The body limit when the body was offered or not.</param>
    private static (HttpWireHead Wire, CapturedRuleRun Run) ApplyRule(
        HttpWireHead wire, RuleBody? body, int limit, RuleResult result, string message)
    {
        var file = result.File;
        try
        {
            var run = result.Run with { BodyOffered = body is not null, BodyLimit = limit };
            var replacementLength = result.ReplacementLength;
            if (run.Outcome != RuleOutcome.Applied || (run.Edits.Count == 0 && replacementLength is null))
            {
                return (wire, run);
            }

            HttpWireHead edited;
            try
            {
                if (replacementLength is not null && body is null)
                {
                    throw new HttpWireException("The rule replaced a body that Overture did not offer to it.");
                }

                if (result.Body is not null && file is not null)
                {
                    throw new HttpWireException("The rules worker returned two replacement bodies.");
                }

                if (replacementLength > limit)
                {
                    throw new HttpWireException($"The replacement body exceeds {RuleLimits.Describe(limit)}.");
                }

                edited = wire.WithEdits(run.Edits, replacementLength);
            }
            catch (HttpWireException exception)
            {
                return (wire, run with
                {
                    Outcome = RuleOutcome.InvalidEdit,
                    Error = $"{exception.Message} None of the rule's changes were applied, and the original {message} was forwarded."
                });
            }

            if (result.Body is { } replacement)
            {
                body!.Replace(replacement);
            }
            else if (file is not null)
            {
                body!.Replace(file);
                // The body owns it now.
                file = null;
            }

            return (edited, run with { ReplacedBodyLength = replacementLength });
        }
        finally
        {
            file?.Dispose();
        }
    }

    /// <summary>
    /// Checks a rule's answer and its edits to the request, which the capture shows. Returns the edited request, or
    /// null and a run that says why none of it applies, so the original request is forwarded.
    /// </summary>
    private static (HttpWireHead? Request, CapturedRuleRun Run) PrepareAnswer(
        HttpWireHead request, RuleBody? body, int limit, RuleResult result)
    {
        var answer = result.Answer!;
        var run = result.Run with { BodyOffered = body is not null, BodyLimit = limit };
        var length = result.ReplacementLength ?? 0;
        try
        {
            if (result.Body is not null && result.File is not null)
            {
                throw new HttpWireException("The rules worker returned two answer bodies.");
            }

            if (answer.StatusCode is < 200 or > 599)
            {
                throw new HttpWireException($"{answer.StatusCode} is not a final status code an answer can have.");
            }

            if (length > 0 && answer.StatusCode is 204 or 304)
            {
                throw new HttpWireException($"A {answer.StatusCode} answer can't have a body.");
            }

            if (length > limit)
            {
                throw new HttpWireException($"The answer's body exceeds {RuleLimits.Describe(limit)}.");
            }

            var edited = request.WithEdits(run.Edits);
            // Checks the answer's head as the largest it can be; AnswerAsync makes it once it knows the connection.
            HttpWireHead.CreateResponse(answer.StatusCode, answer.Headers, length, closes: true);
            return (edited, run with { AnsweredWith = answer.StatusCode });
        }
        catch (HttpWireException exception)
        {
            return (null, run with
            {
                Outcome = RuleOutcome.InvalidEdit,
                Error = $"{exception.Message} None of the rule's changes were applied, and the original request was " +
                    "sent to the server."
            });
        }
    }

    /// <summary>
    /// Sends a rule's answer to the client in place of the server's response. Returns whether the connection can
    /// carry another request.
    /// </summary>
    /// <param name="requestBody">The request body, if rules buffered it; otherwise it may still be on its way.</param>
    /// <param name="answer">The answer, which <see cref="PrepareAnswer"/> accepted.</param>
    /// <param name="body">The answer's body when the worker sent it inline.</param>
    /// <param name="file">The answer's body when the worker wrote it to a file.</param>
    private static async Task<bool> AnswerAsync(
        HttpConnection client, HttpRequestHead request, RuleBody? requestBody, RuleAnswer answer, byte[]? body,
        ReplacementFile? file, ExchangeCapture? capture, NetworkThrottle? throttle, CancellationToken cancellationToken)
    {
        long? length = request.Wire.IsChunked ? null : request.Wire.ContentLength ?? 0L;
        var unread = requestBody is null && length != 0;
        // A client waiting for 100 Continue sends its body only if told to, so it is answered at once and the
        // connection closes, as it would if a server refused the body.
        var closes = (unread && request.Wire.Values("Expect").Any()) || request.Wire.ClosesConnection(request.Version);
        var bodyLength = body?.Length ?? file?.Length ?? 0;
        var head = HttpWireHead.CreateResponse(answer.StatusCode, answer.Headers, bodyLength, closes);
        if (capture is not null)
        {
            capture.HasRequestBody = length != 0;
            capture.Note = AnsweredNote;
            capture.Publish(CaptureState.InProgress);
        }

        try
        {
            // Read the rest of the request as the server would have, so the connection stays in step and the capture
            // has the body.
            if (unread && !closes)
            {
                await HttpWireBody.CopyAsync(request.Wire, client.Input, Stream.Null, length, capture?.RequestBody, cancellationToken);
            }
            else if (requestBody is not null && capture is not null)
            {
                await requestBody.WriteToAsync(Stream.Null, capture.RequestBody, cancellationToken);
            }

            if (throttle is not null)
            {
                await throttle.WaitAsync(cancellationToken);
            }

            await using var toClient = new ThrottledStream(client.Stream, throttle?.Download);
            var sendsBody = request.Method != "HEAD" && bodyLength > 0;
            if (capture is not null)
            {
                capture.MarkFirstByte();
                capture.StatusCode = answer.StatusCode;
                capture.ResponseHeaders = head.CaptureHeaders();
                capture.HasResponseBody = sendsBody;
            }

            await head.WriteAsync(toClient, null, null, request: false, cancellationToken);
            if (sendsBody && file is not null)
            {
                await RuleBody.CopyFromFileAsync(file.File.SafeFileHandle, file.Length, toClient, capture?.ResponseBody, cancellationToken);
            }
            else if (sendsBody)
            {
                await toClient.WriteAsync(body, cancellationToken);
                await toClient.FlushAsync(cancellationToken);
                capture?.ResponseBody.Record(body);
            }

            if (capture is not null)
            {
                capture.ResponseBody.Complete();
                capture.MarkDownloaded();
                capture.Publish(CaptureState.Completed);
            }

            return !closes;
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException)
        {
            HttpErrorResponse.Fail(capture, exception is HttpWireException or EndOfStreamException
                ? "The request body was malformed or ended early, so the rule's answer was not sent."
                : "The client closed the connection before the answer finished.");
            return false;
        }
    }

    /// <summary>Buffers a body for rules, or returns <see langword="null"/> if there is nowhere to buffer it.</summary>
    private async Task<RuleBody?> OfferBodyAsync(PipeReader input, long length, int limit, CancellationToken cancellationToken)
    {
        RuleBody? body = null;
        try
        {
            body = RuleBody.TryCreate(length, rules.BodyFolder, limit, out var failure);
            if (body is null)
            {
                ProxyLog.RuleBodyFileFailed(logger, failure);
                return null;
            }

            await body.ReadAsync(input, cancellationToken);
            var offered = body;
            // The caller owns it now.
            body = null;
            return offered;
        }
        finally
        {
            body?.Dispose();
        }
    }

    private async Task<HttpRequestHead?> ReadRequestAsync(HttpConnection client, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(IdleTimeout);
            var wire = await HttpWireHead.ReadAsync(client.Input, timeout.Token);
            return wire is null ? null : HttpRequestHead.Parse(wire);
        }
        catch (HttpWireException exception)
        {
            if (Records(client))
            {
                var capture = new ExchangeCapture(
                    outbox, CaptureKind.Http, "—", "(request rejected before forwarding)", client.ClientProcess)
                {
                    StatusCode = 400,
                    ResendId = client.ResendId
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
        HttpConnection upstream, Stream toClient, CancellationToken cancellationToken)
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

            await wire.WriteAsync(toClient, null, null, request: false, cancellationToken);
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
    /// <param name="throttle">The simulated slow network, if any, between the client and the server.</param>
    private async Task<bool> ExchangeAsync(
        HttpConnection client, HttpConnection upstream, HttpRequestHead request, RuleBody? requestBody, string url,
        byte[]? startLine, string? host, ExchangeCapture? capture, NetworkThrottle? throttle,
        CancellationToken cancellationToken)
    {
        // Only what passes between the client and the server is slowed down; the proxy's own error responses are not.
        await using var toClient = new ThrottledStream(client.Stream, throttle?.Download);
        await using var toServer = new ThrottledStream(upstream.Stream, throttle?.Upload);
        using var exchange = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task? upload = null;
        Task<HttpResponseHead>? reading = null;
        var watch = WatchResponseClientAsync(client.Socket, exchange);
        var responseStarted = false;
        RuleBody? responseBody = null;
        try
        {
            if (throttle is not null)
            {
                await throttle.WaitAsync(exchange.Token);
            }

            await request.Wire.WriteAsync(toServer, startLine, host, request: true, exchange.Token);
            long? length = request.Wire.IsChunked ? null : request.Wire.ContentLength ?? 0L;
            var hasUpload = length != 0;
            if (capture is not null)
            {
                capture.HasRequestBody = hasUpload;
            }

            // Reading while the upload is active handles 100 Continue and early final responses without a deadlock.
            upload = requestBody is not null
                ? requestBody.WriteToAsync(toServer, capture?.RequestBody, exchange.Token)
                : hasUpload
                    ? HttpWireBody.CopyAsync(request.Wire, client.Input, toServer, length, capture?.RequestBody, exchange.Token)
                    : Task.CompletedTask;
            reading = ReadResponseAsync(upstream, toClient, exchange.Token);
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
            if (!switching && rules.HasResponseRule)
            {
                var limit = rules.BodyLimit;
                responseBody = OffersResponseBody(request.Method, response, responseLength, limit)
                    ? await OfferBodyAsync(upstream.Input, responseLength!.Value, limit, exchange.Token)
                    : null;
                var result = await rules.RunResponseRuleAsync(
                    new RuleResponse(request.Method, url, response.StatusCode, response.Wire.CaptureHeaders(),
                        responseBody?.InlineOriginal, responseBody?.OriginalPath, responseBody?.Limit),
                    exchange.Token);
                if (result is not null)
                {
                    (var wire, var run) = ApplyRule(response.Wire, responseBody, limit, result, "response");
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
            await response.Wire.WriteAsync(toClient, null, null, request: false, exchange.Token);
            if (switching)
            {
                await ByteRelay.RunAsync(client, upstream, capture, throttle, allowHalfClose: false, exchange.Token);
                return false;
            }

            if (responseBody is not null)
            {
                await responseBody.WriteToAsync(toClient, capture?.ResponseBody, exchange.Token);
            }
            else
            {
                await HttpWireBody.CopyAsync(
                    response.Wire, upstream.Input, toClient, responseLength, capture?.ResponseBody, exchange.Token);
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
            responseBody?.Dispose();
        }

        return false;
    }
}
