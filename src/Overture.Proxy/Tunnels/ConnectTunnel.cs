using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using Overture.Contracts.Captures;
using Overture.Proxy.Capture;
using Overture.Proxy.Http;
using Overture.Proxy.Throttling;
using Overture.Proxy.Transport;

namespace Overture.Proxy.Tunnels;

internal sealed class ConnectTunnel(
    CaptureOutbox outbox, InspectionPolicy inspection, ThrottlePolicy throttling, ILogger logger, ProxyEndpoints endpoints)
{
    public const string NotInspectedReason =
        "HTTPS inspection is off, so Overture relayed this connection without decrypting it. " +
        "The requests inside the tunnel are not visible.";

    public const string NotTlsReason =
        "The client did not start TLS in this tunnel, so Overture relayed it without inspecting it.";

    public const string InspectedNote =
        "HTTPS inspection decrypted this tunnel. Its requests appear as separate captures.";

    public const string NoRequestNote =
        "The client finished the TLS handshake but sent no request before the tunnel closed. Browsers open " +
        "connections in advance and close the ones they don't use. A client that rejects Overture's certificate " +
        "without sending an alert looks the same.";

    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);

    public async Task HandleAsync(
        HttpConnection client, HttpRequestHead request, HttpForwarder forwarder, CancellationToken cancellationToken)
    {
        var capture = outbox.IsRecording
            ? new ExchangeCapture(outbox, CaptureKind.Tunnel, "CONNECT", request.Target, client.ClientProcess)
            {
                RequestHeaders = request.Wire.CaptureHeaders()
            }
            : null;

        if (!TryResolveAuthority(request, out var address))
        {
            await HttpErrorResponse.WriteAsync(
                client.Stream, capture, 400, "The CONNECT request was malformed.", cancellationToken);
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

        capture?.Publish(CaptureState.InProgress);
        Socket? socket = null;
        try
        {
            // Opening a connection takes a round trip on a slow network too.
            if (throttle is not null)
            {
                await throttle.WaitAsync(cancellationToken);
            }

            var (connected, elapsed) = await UpstreamConnector.ConnectSocketAsync(address.IdnHost, address.Port, cancellationToken);
            socket = connected;
            if (endpoints.TargetsProxy(socket))
            {
                await HttpErrorResponse.WriteAsync(
                    client.Stream, capture, 508, "The request targets the proxy itself.", cancellationToken);
                return;
            }

            if (capture is not null)
            {
                capture.ConnectTime = elapsed;
            }

            await client.Stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), cancellationToken);
            await client.Stream.FlushAsync(cancellationToken);
            if (capture is not null)
            {
                capture.StatusCode = 200;
            }

            var snapshot = inspection.Current;
            string reason;
            if (!snapshot.Enabled || snapshot.Authority is null)
            {
                reason = NotInspectedReason;
            }
            else if (InspectionPolicy.IsExcluded(snapshot.ExcludedHosts, address.IdnHost))
            {
                reason = $"{address.IdnHost} is excluded from HTTPS inspection, so Overture relayed this connection without decrypting it.";
            }
            else if (!await HttpPipe.StartsWithTlsAsync(client.Input, cancellationToken))
            {
                reason = NotTlsReason;
            }
            else
            {
                await InspectAsync(client, forwarder, address, snapshot.Authority, socket, elapsed, capture, cancellationToken);
                return;
            }

            if (capture is not null)
            {
                capture.TunnelReason = reason;
                capture.Publish(CaptureState.InProgress);
            }

            await using var stream = new NetworkStream(socket, ownsSocket: false);
            await using var upstream = new HttpConnection(socket, stream);
            await ByteRelay.RunAsync(client, upstream, capture, throttle, allowHalfClose: true, cancellationToken);
        }
        catch (SocketException exception) when (socket is null)
        {
            await HttpErrorResponse.WriteAsync(
                client.Stream, capture, 502, FailureDescriptions.DescribeConnection(exception.SocketErrorCode), cancellationToken);
        }
        catch (TimeoutException exception) when (socket is null)
        {
            await HttpErrorResponse.WriteAsync(
                client.Stream, capture, 504, exception.Message, cancellationToken, FailureKind.TimedOut);
        }
        catch (Exception exception) when (
            cancellationToken.IsCancellationRequested &&
            exception is (IOException or SocketException or OperationCanceledException))
        {
            HttpErrorResponse.FailProxyStopped(capture);
        }
        catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException)
        {
            HttpErrorResponse.Fail(capture, "The client closed the connection before the tunnel finished.", FailureKind.ClientClosed);
        }
        catch (Exception exception)
        {
            ProxyLog.TunnelFailed(logger, exception.GetType().FullName);
            HttpErrorResponse.Fail(capture, "The proxy failed while relaying the tunnel.");
        }
        finally
        {
            socket?.Dispose();
        }
    }

    private static bool TryResolveAuthority(HttpRequestHead request, [NotNullWhen(true)] out Uri? address)
    {
        address = null;
        return !request.Wire.IsChunked && request.Wire.ContentLength is null or 0 &&
            !request.Target.Contains('/') && !request.Target.Contains('?') &&
            Uri.TryCreate("tcp://" + request.Target, UriKind.Absolute, out address) &&
            address.Port is > 0 and <= 65535 && address.UserInfo.Length == 0 &&
            address.HostNameType is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6;
    }

    private static ValueTask<SslServerAuthenticationOptions> SelectServerOptions(
        SslStream stream, SslClientHelloInfo clientHello, object? state, CancellationToken cancellationToken)
    {
        var (authority, connectHost) = ((CertificateAuthority, string))state!;
        var host = string.IsNullOrEmpty(clientHello.ServerName) ? connectHost : clientHello.ServerName;
        return ValueTask.FromResult(new SslServerAuthenticationOptions
        {
            ServerCertificateContext = authority.GetContext(host),
            ApplicationProtocols = [SslApplicationProtocol.Http11],
            ClientCertificateRequired = false
        });
    }

    private static async Task InspectAsync(
        HttpConnection client, HttpForwarder forwarder, Uri address, CertificateAuthority authority,
        Socket upstream, TimeSpan connectTime, ExchangeCapture? capture, CancellationToken cancellationToken)
    {
        using var buffered = new BufferedConnectionStream(client.Input, client.Stream);
        await using var tls = new SslStream(buffered, leaveInnerStreamOpen: true);
        try
        {
            using (var handshake = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                handshake.CancelAfter(HandshakeTimeout);
                try
                {
                    await tls.AuthenticateAsServerAsync(SelectServerOptions, (authority, address.IdnHost), handshake.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    HttpErrorResponse.Fail(capture,
                        $"The client did not finish the TLS handshake within {HandshakeTimeout.TotalSeconds:0} s.",
                        FailureKind.TimedOut);
                    return;
                }
            }

            await using var decrypted = new HttpConnection(client.Socket, tls, client.ClientProcess);
            var clientTls = new CapturedTls(tls.SslProtocol.ToString(), tls.NegotiatedCipherSuite.ToString());
            if (capture is not null)
            {
                capture.IsInspected = true;
                capture.ClientTls = clientTls;
            }

            // A client can finish its part of a TLS 1.3 handshake, then reject our certificate with an alert, which
            // fails this read. Browsers also open connections in advance and close them unused, which is no failure.
            if (!await ReceivesRequestAsync(decrypted.Input, cancellationToken))
            {
                CompleteTunnel(capture, NoRequestNote, buffered);
                return;
            }

            using var tunnel = new InspectedTunnel(address.IdnHost, address.Port, clientTls, upstream, connectTime);
            if (capture is not null)
            {
                capture.Note = InspectedNote;
                capture.Publish(CaptureState.InProgress);
            }

            // Preserve both read-ahead buffers. The same HTTP engine reads plaintext or TLS.
            await forwarder.ServeAsync(decrypted, tunnel, cancellationToken);
            CompleteTunnel(capture, InspectedNote, buffered);
        }
        catch (Exception exception) when (
            cancellationToken.IsCancellationRequested &&
            exception is (AuthenticationException or IOException or OperationCanceledException))
        {
            // Like a relayed tunnel, one that was open did its job until the proxy stopped.
            if (tls.IsAuthenticated)
            {
                CompleteTunnel(capture, capture?.Note, buffered);
            }
            else
            {
                HttpErrorResponse.FailProxyStopped(capture);
            }
        }
        catch (Exception exception) when (exception is AuthenticationException or IOException or OperationCanceledException)
        {
            FailClientTls(capture, address.IdnHost);
        }
    }

    /// <summary>
    /// Waits for the client's first decrypted bytes, as long as for any request. Returns false if the client closes
    /// the tunnel or leaves it idle without sending any.
    /// </summary>
    private static async Task<bool> ReceivesRequestAsync(PipeReader input, CancellationToken cancellationToken)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        idle.CancelAfter(HttpForwarder.IdleTimeout);
        try
        {
            var first = await input.ReadAsync(idle.Token);
            var empty = first.Buffer.IsEmpty;
            input.AdvanceTo(first.Buffer.Start);
            return !empty;
        }
        catch (OperationCanceledException) when (idle.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private static void CompleteTunnel(ExchangeCapture? capture, string? note, BufferedConnectionStream buffered)
    {
        if (capture is null)
        {
            return;
        }

        capture.Note = note;
        capture.BytesSent = buffered.BytesRead;
        capture.BytesReceived = buffered.BytesWritten;
        capture.Publish(CaptureState.Completed);
    }

    private static void FailClientTls(ExchangeCapture? capture, string host)
    {
        if (capture is null)
        {
            return;
        }

        capture.Note = null;
        capture.IsInspected = false;
        HttpErrorResponse.Fail(capture,
            "The TLS handshake with the client failed. If the client does not trust Overture's certificate, " +
            $"trust it in that client, or exclude {host} from HTTPS inspection.");
    }
}
