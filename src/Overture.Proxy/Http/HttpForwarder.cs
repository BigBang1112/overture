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
                        DisplayUrl(request.Target, tunnel))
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

                if (rules.HasRequestRule)
                {
                    var (edited, run) = await RunRequestRuleAsync(request, address, cancellationToken);
                    request = edited;
                    if (capture is not null && run is not null)
                    {
                        capture.RequestRule = run;
                        capture.RequestHeaders = request.Wire.CaptureHeaders();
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
                if (!await ExchangeAsync(client, upstream.Transport, request, replaceLine, host, capture, cancellationToken))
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

    /// <summary>Runs the request rule and applies its edits, or keeps the original request if they can't all apply.</summary>
    private async Task<(HttpRequestHead Request, CapturedRuleRun? Run)> RunRequestRuleAsync(
        HttpRequestHead request, Uri address, CancellationToken cancellationToken)
    {
        var run = await rules.RunRequestRuleAsync(
            new RuleRequest(request.Method, address.AbsoluteUri, request.Wire.CaptureHeaders()), cancellationToken);
        if (run is not { Outcome: RuleOutcome.Applied, Edits.Count: > 0 })
        {
            return (request, run);
        }

        try
        {
            return (request with { Wire = request.Wire.WithEdits(run.Edits) }, run);
        }
        catch (HttpWireException exception)
        {
            return (request, run with
            {
                Outcome = RuleOutcome.InvalidEdit,
                Error = exception.Message + " None of the rule's edits were applied, and the original request was forwarded."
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
                var capture = new ExchangeCapture(outbox, CaptureKind.Http, "—", "(request rejected before forwarding)")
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

    private async Task<bool> ExchangeAsync(
        HttpConnection client, HttpConnection upstream, HttpRequestHead request, byte[]? startLine, string? host,
        ExchangeCapture? capture, CancellationToken cancellationToken)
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
            upload = hasUpload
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

            var responseLength = response.BodyLength(request.Method);
            if (capture is not null)
            {
                capture.MarkFirstByte();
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

            await HttpWireBody.CopyAsync(
                response.Wire, upstream.Input, client.Stream, responseLength, capture?.ResponseBody, exchange.Token);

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
