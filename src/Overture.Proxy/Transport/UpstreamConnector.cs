using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using Overture.Contracts.Captures;
using Overture.Proxy.Capture;
using Overture.Proxy.Http;
using Overture.Proxy.Tunnels;

namespace Overture.Proxy.Transport;

internal static class UpstreamConnector
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    /// <exception cref="TimeoutException">The server didn't accept in time; the message suits the inspector.</exception>
    public static async Task<(Socket Socket, TimeSpan Elapsed)> ConnectSocketAsync(
        string host, int port, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        Socket? socket = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ConnectTimeout);
        try
        {
            socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            await socket.ConnectAsync(new DnsEndPoint(host, port), timeout.Token);
            var connected = socket;
            socket = null;
            return (connected, Stopwatch.GetElapsedTime(started));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Connecting to the server timed out after {ConnectTimeout.TotalSeconds:0} s.");
        }
        catch (SocketException exception) when (exception.SocketErrorCode == SocketError.TimedOut)
        {
            throw new TimeoutException(FailureDescriptions.DescribeConnection(exception.SocketErrorCode));
        }
        finally
        {
            socket?.Dispose();
        }
    }

    /// <exception cref="TimeoutException">Connecting or the TLS handshake took too long.</exception>
    public static async Task<UpstreamConnection> OpenAsync(
        Uri address, InspectedTunnel? tunnel, bool allowInvalidCertificate, ExchangeCapture? capture,
        CancellationToken cancellationToken)
    {
        var initial = tunnel?.TakeSocket();
        var (socket, elapsed) = initial is null
            ? await ConnectSocketAsync(address.IdnHost, address.Port, cancellationToken)
            : (initial, tunnel!.InitialConnectTime);
        if (capture is not null)
        {
            capture.ConnectTime = elapsed;
        }

        Socket? ownedSocket = socket;
        NetworkStream? network = null;
        SslStream? tls = null;
        try
        {
            // These streams transfer to SslStream or UpstreamConnection only after successful construction.
#pragma warning disable CA2000
            network = new NetworkStream(socket, ownsSocket: false);
#pragma warning restore CA2000
            CapturedTls? tlsInfo = null;
            if (tunnel is not null)
            {
#pragma warning disable CA2000
                tls = new SslStream(network, leaveInnerStreamOpen: false);
#pragma warning restore CA2000
                network = null;
                var started = Stopwatch.GetTimestamp();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(ConnectTimeout);
                string? certificateProblem = null;
                try
                {
                    await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                    {
                        TargetHost = tunnel.Host,
                        ApplicationProtocols = [SslApplicationProtocol.Http11],
                        RemoteCertificateValidationCallback = (_, certificate, chain, errors) =>
                            UpstreamTrust.Validate(
                                tunnel.Host, allowInvalidCertificate, certificate, chain, errors, out certificateProblem)
                    }, timeout.Token);
                }
                catch (AuthenticationException) when (certificateProblem is not null)
                {
                    throw new HttpWireException(certificateProblem);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException(
                        $"The TLS handshake with the server timed out after {ConnectTimeout.TotalSeconds:0} s.");
                }

                tlsInfo = new CapturedTls(
                    tls.SslProtocol.ToString(), tls.NegotiatedCipherSuite.ToString(), certificateProblem);
                if (capture is not null)
                {
                    capture.TlsTime = Stopwatch.GetElapsedTime(started);
                    capture.UpstreamTls = tlsInfo;
                }
            }

            var connection = new UpstreamConnection(address.IdnHost, address.Port, socket, (Stream?)tls ?? network!, tlsInfo);
            ownedSocket = null;
            network = null;
            tls = null;
            return connection;
        }
        finally
        {
            ownedSocket?.Dispose();
            if (tls is not null)
            {
                await tls.DisposeAsync();
            }

            if (network is not null)
            {
                await network.DisposeAsync();
            }
        }
    }
}
