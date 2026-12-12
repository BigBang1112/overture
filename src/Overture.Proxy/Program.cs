using System.Net;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging.Console;
using Overture.Contracts;
using Overture.Proxy;

var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
{
    // The launcher owns the endpoint; do not load Kestrel endpoints from appsettings.
    EnvironmentName = Environments.Production
});
builder.Configuration.Sources.Clear();

// Diagnostics go to stderr as JSON lines; stdout carries only protocol frames.
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options =>
{
    options.TimestampFormat = "O";
    options.UseUtcTimestamp = true;
});
builder.Logging.AddFilter("Microsoft", LogLevel.None);
builder.Logging.AddFilter("System", LogLevel.None);
builder.Services.Configure<ConsoleLoggerOptions>(options =>
{
    options.LogToStandardErrorThreshold = LogLevel.Trace;
    // Logging must never hold up forwarding.
    options.QueueFullMode = ConsoleLoggerQueueFullMode.DropWrite;
    options.MaxQueueLength = 1024;
});

var outbox = new CaptureOutbox();
var endpoints = new ProxyEndpoints();
builder.Services.AddSingleton(outbox);
builder.Services.AddSingleton(endpoints);
builder.Services.AddSingleton<InspectionPolicy>();
builder.Services.AddSingleton<ConnectTunnel>();

ListenOptions? proxyListener = null;
ListenOptions? sampleListener = null;
builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;

    // A proxy passes uploads and slow streams through, so Kestrel's origin-server limits do not apply.
    options.Limits.MaxRequestBodySize = null;
    options.Limits.MinRequestBodyDataRate = null;
    options.Limits.MinResponseDataRate = null;

    options.Listen(IPAddress.Loopback, 0, endpoint =>
    {
        proxyListener = endpoint;
        endpoint.Protocols = HttpProtocols.Http1;
        endpoint.Use(endpoint.ApplicationServices.GetRequiredService<ConnectTunnel>().Wrap);
    });
    options.Listen(IPAddress.Loopback, 0, endpoint =>
    {
        sampleListener = endpoint;
        endpoint.Protocols = HttpProtocols.Http1;
    });
});

using var handler = new SocketsHttpHandler
{
    UseProxy = false,
    UseCookies = false,
    AllowAutoRedirect = false,
    AutomaticDecompression = DecompressionMethods.None,
    ActivityHeadersPropagator = null,
    ConnectTimeout = TimeSpan.FromSeconds(10),
    ConnectCallback = UpstreamConnector.ConnectAsync
};
using var upstream = new HttpMessageInvoker(handler, disposeHandler: false);
builder.Services.AddSingleton(upstream);
builder.Services.AddSingleton<HttpForwarder>();

await using var app = builder.Build();
var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Overture.Proxy");
var forwarder = app.Services.GetRequiredService<HttpForwarder>();
var inspection = app.Services.GetRequiredService<InspectionPolicy>();
app.Run(context => context.Connection.LocalPort == endpoints.SamplePort && endpoints.SamplePort != 0
    ? SampleServer.HandleAsync(context)
    : forwarder.ForwardAsync(context));

using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(app.Lifetime.ApplicationStopping);
using var parentInput = Console.OpenStandardInput();
using var eventOutput = Console.OpenStandardOutput();
await app.StartAsync(shutdown.Token);

try
{
    endpoints.ProxyPort = proxyListener!.IPEndPoint!.Port;
    endpoints.SamplePort = sampleListener!.IPEndPoint!.Port;
    ProxyLog.Listening(logger, endpoints.ProxyPort, endpoints.SamplePort);
    await ProxyFraming.WriteEventAsync(
        eventOutput, new ProxyListening(endpoints.ProxyPort, endpoints.SamplePort), shutdown.Token);
    await ProxyFraming.WriteEventAsync(eventOutput, new RecordingChanged(outbox.IsRecording), shutdown.Token);
    await ProxyFraming.WriteEventAsync(eventOutput, inspection.Initialize(), shutdown.Token);

    // Closing stdin stops the child even if the desktop process exits unexpectedly.
    var commands = ReadCommandsAsync(shutdown.Token);
    var reporting = ReportEventsAsync(shutdown.Token);
    var completed = await Task.WhenAny(commands, reporting);
    if (completed == commands)
    {
        await commands;
        ProxyLog.Stopping(logger, "the desktop closed its channel");
        await shutdown.CancelAsync();
    }

    await reporting;
}
catch (IOException exception)
{
    ProxyLog.ChannelFailed(logger, exception.GetType().FullName);
}
catch (InvalidDataException exception)
{
    ProxyLog.ChannelFailed(logger, exception.GetType().FullName);
}
catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
{
}
finally
{
    await shutdown.CancelAsync();
    await app.StopAsync();
}

async Task ReadCommandsAsync(CancellationToken cancellationToken)
{
    while (await ProxyFraming.ReadCommandAsync(parentInput, cancellationToken) is { } command)
    {
        switch (command)
        {
            case SetRecording setRecording:
                outbox.SetRecording(setRecording.IsRecording);
                ProxyLog.RecordingChanged(logger, setRecording.IsRecording ? "resumed" : "paused");
                break;
            case ConfigureInspection configure:
                outbox.Enqueue(inspection.Configure(configure.Enabled, configure.ExcludedHosts));
                break;
            case PrepareCertificateAuthority:
                outbox.Enqueue(inspection.Prepare());
                break;
            case DeleteCertificateAuthority:
                outbox.Enqueue(inspection.Delete());
                break;
        }
    }
}

async Task ReportEventsAsync(CancellationToken cancellationToken)
{
    await foreach (var message in outbox.ReadAllAsync(cancellationToken))
    {
        var payload = ProxyFraming.SerializeEvent(message);
        if (payload.Length > ProxyFraming.MaxFrameSize && message is CapturedExchange capture)
        {
            payload = ProxyFraming.SerializeEvent(capture with
            {
                RequestHeaders = [],
                ResponseHeaders = [],
                RequestBody = null,
                ResponseBody = null,
                DetailsOmitted = true
            });
        }

        if (message is CapturesDropped dropped)
        {
            ProxyLog.CapturesDropped(logger, dropped.Count);
        }

        await ProxyFraming.WritePayloadAsync(eventOutput, payload, cancellationToken);
    }
}
