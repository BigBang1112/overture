using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using Overture.Contracts;

namespace Overture.Proxy;

/// <summary>
/// A decrypted CONNECT tunnel. Requests read from the client are forwarded over this tunnel's own upstream TLS
/// connection, which validates the server's certificate normally and negotiates TLS independently of the client.
/// </summary>
internal sealed class InspectedTunnel : IDisposable
{
    public const string ItemKey = "Overture.InspectedTunnel";

    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);
    private readonly SocketsHttpHandler _handler;
    private Socket? _initialSocket;
    private TimeSpan? _initialConnectTime;

    /// <param name="initialSocket">An upstream connection already opened for the CONNECT, used for the first request.</param>
    public InspectedTunnel(string host, int port, CapturedTls clientTls, Socket initialSocket, TimeSpan? initialConnectTime)
    {
        _initialSocket = initialSocket;
        _initialConnectTime = initialConnectTime;
        Host = host;
        Port = port;
        ClientTls = clientTls;
        var authority = IPAddress.TryParse(host, out var address) && address.AddressFamily == AddressFamily.InterNetworkV6
            ? $"[{host}]"
            : host;
        Authority = port == 443 ? authority : $"{authority}:{port}";
        TransportAuthority = $"{authority}:{port}";

        _handler = new SocketsHttpHandler
        {
            UseProxy = false,
            UseCookies = false,
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            ActivityHeadersPropagator = null,
            // Requests on one client connection arrive one at a time, so one upstream connection mirrors it.
            MaxConnectionsPerServer = 1,
            RequestHeaderEncodingSelector = HeaderEncoding.ForHandler,
            ResponseHeaderEncodingSelector = HeaderEncoding.ForHandler,
            ConnectCallback = ConnectAsync
        };
        Invoker = new HttpMessageInvoker(_handler, disposeHandler: false);
    }

    public string Host { get; }

    public int Port { get; }

    /// <summary>The host as it appears in https URLs, without the default port.</summary>
    public string Authority { get; }

    public CapturedTls ClientTls { get; }

    /// <summary>TLS of the upstream connection currently in use.</summary>
    public CapturedTls? UpstreamTls { get; private set; }

    public HttpMessageInvoker Invoker { get; }

    private string TransportAuthority { get; }

    /// <summary>
    /// The address given to the handler. TLS is already established by <see cref="ConnectAsync"/>, so the handler
    /// sees a plain HTTP connection and sends origin-form requests over it.
    /// </summary>
    public bool TryCreateTransportUri(string pathAndQuery, [NotNullWhen(true)] out Uri? address)
    {
        return Uri.TryCreate($"http://{TransportAuthority}{pathAndQuery}", UriKind.Absolute, out address);
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _initialSocket, null)?.Dispose();
        Invoker.Dispose();
        _handler.Dispose();
    }

    /// <summary>Opens the upstream TCP connection, reusing the one opened for the CONNECT the first time.</summary>
    private async Task<NetworkStream> OpenStreamAsync(UpstreamConnection? connection, CancellationToken cancellationToken)
    {
        var initial = Interlocked.Exchange(ref _initialSocket, null);
        if (initial is not null)
        {
            if (connection is not null)
            {
                connection.ConnectTime = _initialConnectTime;
            }

            _initialConnectTime = null;
            return new NetworkStream(initial, ownsSocket: true);
        }

        var started = Stopwatch.GetTimestamp();
        Socket? socket = null;
        NetworkStream stream;
        try
        {
            socket = new Socket(SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true
            };
            await socket.ConnectAsync(new DnsEndPoint(Host, Port), cancellationToken);
            stream = new NetworkStream(socket, ownsSocket: true);
            socket = null;
        }
        finally
        {
            socket?.Dispose();
        }

        if (connection is not null)
        {
            connection.ConnectTime = Stopwatch.GetElapsedTime(started);
        }

        return stream;
    }

    private async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        context.InitialRequestMessage.Options.TryGetValue(UpstreamConnection.Key, out var connection);
        SslStream? tls = null;
        try
        {
            tls = new SslStream(await OpenStreamAsync(connection, cancellationToken), leaveInnerStreamOpen: false);
            var connected = Stopwatch.GetTimestamp();

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(HandshakeTimeout);
            await tls.AuthenticateAsClientAsync(
                new SslClientAuthenticationOptions
                {
                    // Host names are sent as SNI; IP addresses are matched against the certificate instead.
                    TargetHost = Host,
                    ApplicationProtocols = [SslApplicationProtocol.Http11],
                    RemoteCertificateValidationCallback = (_, certificate, chain, errors) =>
                    {
                        var valid = UpstreamTrust.Validate(Host, certificate, chain, errors, out var failure);
                        if (connection is not null)
                        {
                            connection.TlsFailure = failure;
                        }

                        return valid;
                    }
                },
                timeout.Token);

            var tlsInfo = new CapturedTls(tls.SslProtocol.ToString(), tls.NegotiatedCipherSuite.ToString());
            UpstreamTls = tlsInfo;
            if (connection is not null)
            {
                connection.TlsTime = Stopwatch.GetElapsedTime(connected);
                connection.Tls = tlsInfo;
            }

            var established = tls;
            tls = null;
            return established;
        }
        finally
        {
            if (tls is not null)
            {
                await tls.DisposeAsync();
            }
        }
    }
}
