using System.Net;
using System.Threading.Channels;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Overture.Contracts;
using Overture.Proxy;

var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
{
    // The launcher owns the endpoint; do not load Kestrel endpoints from appsettings.
    EnvironmentName = Environments.Production
});
builder.Configuration.Sources.Clear();
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.Listen(IPAddress.Loopback, 0, endpoint => endpoint.Protocols = HttpProtocols.Http1);
});

long droppedCaptures = 0;
var captures = Channel.CreateBounded<CapturedExchange>(
    new BoundedChannelOptions(256)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.DropOldest
    },
    _ => Interlocked.Increment(ref droppedCaptures));

using var handler = new SocketsHttpHandler
{
    UseProxy = false,
    UseCookies = false,
    AllowAutoRedirect = false,
    ActivityHeadersPropagator = null,
    ConnectTimeout = TimeSpan.FromSeconds(10)
};
using var upstream = new HttpMessageInvoker(handler, disposeHandler: false);

await using var app = builder.Build();
var forwarder = new HttpForwarder(upstream, captures.Writer);
app.Run(forwarder.ForwardAsync);

using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(app.Lifetime.ApplicationStopping);
using var parentInput = Console.OpenStandardInput();
using var eventOutput = Console.OpenStandardOutput();
await app.StartAsync(shutdown.Token);

try
{
    var address = new Uri(app.Urls.Single());
    await ProxyFraming.WriteAsync(eventOutput, new ProxyListening(address.Port), shutdown.Token);

    // Closing stdin stops the child even if the desktop process exits unexpectedly.
    var parentClosed = parentInput.ReadAsync(new byte[1], shutdown.Token).AsTask();
    var reporting = ReportCapturesAsync(shutdown.Token);
    var completed = await Task.WhenAny(parentClosed, reporting);
    if (completed == parentClosed)
    {
        await parentClosed;
        await shutdown.CancelAsync();
    }

    await reporting;
}
catch (IOException)
{
    // The launcher closed a pipe.
}
catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
{
}
finally
{
    await shutdown.CancelAsync();
    await app.StopAsync();
}

async Task ReportCapturesAsync(CancellationToken cancellationToken)
{
    await foreach (var capture in captures.Reader.ReadAllAsync(cancellationToken))
    {
        var dropped = Interlocked.Exchange(ref droppedCaptures, 0);
        if (dropped > 0)
        {
            await ProxyFraming.WriteAsync(eventOutput, new CapturesDropped(dropped), cancellationToken);
        }

        await ProxyFraming.WriteAsync(eventOutput, capture, cancellationToken);
    }
}
