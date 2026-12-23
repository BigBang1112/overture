using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Overture.Contracts;
using Overture.Contracts.Captures;
using Overture.Contracts.Ipc.Commands;
using Overture.Contracts.Ipc.Events;
using Overture.Desktop.Proxy;

namespace Overture.Tests.Support;

/// <summary>Runs the real proxy process over its real stdin/stdout channel, the way the desktop does.</summary>
internal sealed class ProxyHarness : IAsyncDisposable
{
    private readonly ProxyProcess _process;
    private readonly CancellationTokenSource _stop = new();
    private readonly Channel<ProxyEvent> _events = Channel.CreateUnbounded<ProxyEvent>();
    private readonly Task _reading;

    private ProxyHarness(string dataDirectory, int port)
    {
        DataDirectory = dataDirectory;
        // Not inside the data folder, which some tests make unusable on purpose.
        CaptureFolder = Path.Combine(TestEnvironment.Root, "captures-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(CaptureFolder);
        _process = new ProxyProcess(
            NullLogger.Instance,
            Diagnostics.Enqueue,
            port,
            new DataFolder(dataDirectory),
            CaptureFolder);
        _reading = _process.ReadEventsAsync(message => _events.Writer.TryWrite(message), _stop.Token);
    }

    /// <summary>The proxy's structured stderr log lines.</summary>
    public ConcurrentQueue<string> Diagnostics { get; } = new();

    /// <summary>Every event read so far, in order.</summary>
    public List<ProxyEvent> Seen { get; } = [];

    /// <summary>Issuers of the server certificates that clients from <see cref="CreateClient"/> were shown.</summary>
    public ConcurrentQueue<string> PresentedIssuers { get; } = new();

    /// <summary>This proxy's own data folder, where it keeps its certificate authority.</summary>
    public string DataDirectory { get; }

    /// <summary>Where the proxy writes captured bodies, as the desktop names it for each run.</summary>
    public string CaptureFolder { get; }

    public ProxyListening Listening { get; private set; } = null!;

    public Uri ProxyAddress => new UriBuilder(Uri.UriSchemeHttp, "127.0.0.1", Listening.Port).Uri;

    /// <summary>
    /// Waits for a stderr log line with the text. The proxy writes logs and events on separate streams, so a line
    /// can arrive after the event that followed it.
    /// </summary>
    public async Task WaitForDiagnosticAsync(string text, CancellationToken cancellationToken)
    {
        while (!Diagnostics.Any(line => line.Contains(text, StringComparison.Ordinal)))
        {
            await Task.Delay(20, cancellationToken);
        }
    }

    /// <summary>Starts a proxy and waits until it listens, by default on any free port.</summary>
    public static async Task<ProxyHarness> StartAsync(CancellationToken cancellationToken, int port = 0)
    {
        var harness = Launch(port);
        try
        {
            harness.Listening = await harness.NextAsync<ProxyListening>(_ => true, cancellationToken);
            return harness;
        }
        catch
        {
            await harness.DisposeAsync();
            throw;
        }
    }

    /// <summary>Starts a proxy without waiting for it to listen.</summary>
    /// <param name="dataDirectory">The proxy's data folder; by default a new, empty one.</param>
    public static ProxyHarness Launch(int port, string? dataDirectory = null)
    {
        return new ProxyHarness(dataDirectory ?? TestEnvironment.CreateDataDirectory(), port);
    }

    /// <summary>A client that uses this proxy; see <see cref="TestClients.Create"/>.</summary>
    public HttpClient CreateClient(X509Certificate2? overtureRoot = null, SslProtocols protocols = SslProtocols.None)
    {
        return TestClients.Create(ProxyAddress, overtureRoot, protocols, PresentedIssuers);
    }

    public RemoteCertificateValidationCallback CreateValidator(X509Certificate2? overtureRoot)
    {
        return TestClients.CreateValidator(overtureRoot, PresentedIssuers);
    }

    /// <summary>Turns on HTTPS inspection, which creates the authority, and returns its certificate.</summary>
    public async Task<X509Certificate2> EnableInspectionAsync(
        CancellationToken cancellationToken, params IReadOnlyList<string> excludedHosts)
    {
        await SendAsync(new ConfigureInspection(true, excludedHosts, []), cancellationToken);
        var changed = await NextAsync<InspectionChanged>(change => change.Enabled || change.Error is not null, cancellationToken);
        var authority = changed.Authority ?? throw new InvalidOperationException(changed.Error);
        return X509Certificate2.CreateFromPem(await File.ReadAllTextAsync(authority.CertificatePath, cancellationToken));
    }

    /// <summary>Loads a rules script, or turns rules off with <see langword="null"/>, and returns the result.</summary>
    public async Task<RulesChanged> ConfigureRulesAsync(string? script, CancellationToken cancellationToken)
    {
        await SendAsync(new ConfigureRules(script), cancellationToken);
        return await NextAsync<RulesChanged>(_ => true, cancellationToken);
    }

    /// <summary>Sets the rules body limit, then loads a script so the limit is in effect when this returns.</summary>
    public async Task<RulesChanged> ConfigureRulesAsync(string script, int bodyLimitMiB, CancellationToken cancellationToken)
    {
        // The proxy handles commands in order, so the limit is set before the script's result is reported.
        await SendAsync(new SetRuleBodyLimit(bodyLimitMiB), cancellationToken);
        return await ConfigureRulesAsync(script, cancellationToken);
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

    /// <summary>Stops the proxy the way the desktop does, and adds the events it sent until then to <see cref="Seen"/>.</summary>
    public async Task StopAsync()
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

        while (_events.Reader.TryRead(out var message))
        {
            Seen.Add(message);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        await _process.DisposeAsync();
        _stop.Dispose();
    }
}
