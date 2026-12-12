using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Connections;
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
builder.Logging.AddFilter<ConsoleLoggerProvider>("Microsoft", LogLevel.None);
builder.Logging.AddFilter<ConsoleLoggerProvider>("System", LogLevel.None);

// Kestrel reports requests it rejects only through its logs, and says what was wrong only when its Information
// level is on. Those reports become captures, not diagnostics.
var outbox = new CaptureOutbox();
builder.Services.AddSingleton<ILoggerProvider, RejectedRequestCapture>();
builder.Logging.AddFilter<RejectedRequestCapture>(null, LogLevel.None);
builder.Logging.AddFilter<RejectedRequestCapture>("Microsoft.AspNetCore.Server.Kestrel", LogLevel.Information);
builder.Logging.AddFilter<RejectedRequestCapture>("Microsoft.AspNetCore.Server.Kestrel.BadRequests", LogLevel.Debug);
builder.Services.Configure<ConsoleLoggerOptions>(options =>
{
    options.LogToStandardErrorThreshold = LogLevel.Trace;
    // Logging must never hold up forwarding.
    options.QueueFullMode = ConsoleLoggerQueueFullMode.DropWrite;
    options.MaxQueueLength = 1024;
});

var portIsValid = ProxyPort.TryParseArguments(args, out var requestedPort);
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

    // A forward proxy takes the destination from an absolute-form request target. Some clients send a Host header
    // that differs from it, which Kestrel would otherwise reject with 400 before the request is forwarded.
    options.AllowHostHeaderOverride = true;

    // Header values pass through byte for byte; by default non-ASCII values would fail to forward.
    options.RequestHeaderEncodingSelector = HeaderEncoding.ForKestrel;
    options.ResponseHeaderEncodingSelector = HeaderEncoding.ForKestrel;

    // A proxy passes uploads and slow streams through, so Kestrel's origin-server limits do not apply.
    options.Limits.MaxRequestBodySize = null;
    options.Limits.MinRequestBodyDataRate = null;
    options.Limits.MinResponseDataRate = null;

    options.Listen(IPAddress.Loopback, requestedPort, endpoint =>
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
    RequestHeaderEncodingSelector = HeaderEncoding.ForHandler,
    ResponseHeaderEncodingSelector = HeaderEncoding.ForHandler,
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
if (!portIsValid)
{
    await ProxyFraming.WriteEventAsync(
        eventOutput, new ListenFailed(requestedPort, "The proxy port must be a number from 1 to 65535."), shutdown.Token);
    return 2;
}

try
{
    await app.StartAsync(shutdown.Token);
}
catch (Exception exception) when (exception is IOException or SocketException or AddressInUseException)
{
    ProxyLog.ListenFailed(logger, requestedPort, exception.GetType().FullName);
    await ProxyFraming.WriteEventAsync(
        eventOutput, new ListenFailed(requestedPort, DescribeListenFailure(exception, requestedPort)), shutdown.Token);
    return 1;
}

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

return 0;

static string DescribeListenFailure(Exception exception, int port)
{
    var inUse = exception is AddressInUseException ||
        exception.InnerException is AddressInUseException ||
        exception is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse } ||
        exception.InnerException is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse };
    return inUse
        ? $"Port {port} is already in use by another program. Close it, or choose another port for Overture."
        : $"Overture could not listen on port {port}. The system may reserve it, or it may need administrator " +
          "rights. Choose another port.";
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
