using System.Collections.Concurrent;
using System.Net;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Overture.Contracts;
using Overture.Desktop;

namespace Overture.Tests;

/// <summary>Runs the real proxy process over its real stdin/stdout channel, the way the desktop does.</summary>
internal sealed class ProxyHarness : IAsyncDisposable
{
    private readonly ProxyProcess _process;
    private readonly CancellationTokenSource _stop = new();
    private readonly Channel<ProxyEvent> _events = Channel.CreateUnbounded<ProxyEvent>();
    private readonly Task _reading;

    private ProxyHarness()
    {
        _process = new ProxyProcess(NullLogger.Instance, Diagnostics.Enqueue);
        _reading = _process.ReadEventsAsync(message => _events.Writer.TryWrite(message), _stop.Token);
    }

    /// <summary>The proxy's structured stderr log lines.</summary>
    public ConcurrentQueue<string> Diagnostics { get; } = new();

    /// <summary>Every event read so far, in order.</summary>
    public List<ProxyEvent> Seen { get; } = [];

    public ProxyListening Listening { get; private set; } = null!;

    public Uri ProxyAddress => new UriBuilder(Uri.UriSchemeHttp, "127.0.0.1", Listening.Port).Uri;

    public static async Task<ProxyHarness> StartAsync(CancellationToken cancellationToken)
    {
        var harness = new ProxyHarness();
        harness.Listening = await harness.NextAsync<ProxyListening>(_ => true, cancellationToken);
        return harness;
    }

    public HttpClient CreateClient(LoopbackOrigin origin)
    {
        SocketsHttpHandler? handler = null;
        try
        {
            handler = new SocketsHttpHandler
            {
                Proxy = new WebProxy(ProxyAddress, BypassOnLocal: false),
                UseProxy = true,
                UseCookies = false,
                AllowAutoRedirect = false
            };

            // Test-only trust: accept exactly the origin's throwaway certificate.
            var thumbprint = origin.Certificate.GetCertHashString();
            handler.SslOptions.RemoteCertificateValidationCallback =
                (_, certificate, _, _) => certificate?.GetCertHashString() == thumbprint;
            var client = new HttpClient(handler);
            handler = null;
            return client;
        }
        finally
        {
            handler?.Dispose();
        }
    }

    public Task SendAsync(ProxyCommand command, CancellationToken cancellationToken)
    {
        return _process.SendAsync(command, cancellationToken);
    }

    public Task<CapturedExchange> WaitForCaptureAsync(
        Func<CapturedExchange, bool> predicate, CancellationToken cancellationToken)
    {
        return NextAsync(predicate, cancellationToken);
    }

    public async Task<TEvent> NextAsync<TEvent>(Func<TEvent, bool> predicate, CancellationToken cancellationToken)
        where TEvent : ProxyEvent
    {
        while (true)
        {
            var message = await _events.Reader.ReadAsync(cancellationToken);
            Seen.Add(message);
            if (message is TEvent match && predicate(match))
            {
                return match;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        try
        {
            // Started by this harness's constructor; it ends once the proxy closes stdout.
#pragma warning disable VSTHRD003
            await _reading;
#pragma warning restore VSTHRD003
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException)
        {
        }

        await _process.DisposeAsync();
        _stop.Dispose();
    }
}
