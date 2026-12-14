using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging.Console;
using Overture.Contracts;
using Overture.Contracts.Captures;
using Overture.Contracts.Ipc;
using Overture.Contracts.Ipc.Commands;
using Overture.Contracts.Ipc.Events;
using Overture.Proxy;
using Overture.Proxy.Capture;
using Overture.Proxy.Http;
using Overture.Proxy.Rules;
using Overture.Proxy.Throttling;
using Overture.Proxy.Transport;
using Overture.Proxy.Tunnels;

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

// The desktop names the folder for captured bodies and removes it; a proxy started on its own uses and removes its own.
var givenCaptureFolder = CaptureFolder.FromArguments(args);
var captureFolder = givenCaptureFolder ??
    Path.Combine(OvertureDirectories.Captures, $"proxy-{Environment.ProcessId}-{Guid.NewGuid():N}");
var outbox = new CaptureOutbox(captureFolder);
builder.Services.Configure<ConsoleLoggerOptions>(options =>
{
    options.LogToStandardErrorThreshold = LogLevel.Trace;
    // Logging must never hold up forwarding.
    options.QueueFullMode = ConsoleLoggerQueueFullMode.DropWrite;
    options.MaxQueueLength = 1024;
});

var portIsValid = ProxyPort.TryParseArguments(args, out var requestedPort);
var endpoints = new ProxyEndpoints();
builder.Services.AddSingleton<InspectionPolicy>();

ListenOptions? sampleListener = null;
builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;

    options.Listen(IPAddress.Loopback, 0, endpoint =>
    {
        sampleListener = endpoint;
        endpoint.Protocols = HttpProtocols.Http1;
    });
});

await using var app = builder.Build();
var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Overture.Proxy");
var inspection = app.Services.GetRequiredService<InspectionPolicy>();
app.Run(SampleServer.HandleAsync);

using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(app.Lifetime.ApplicationStopping);
using var parentInput = Console.OpenStandardInput();
using var eventOutput = Console.OpenStandardOutput();
if (!portIsValid)
{
    await ProxyFraming.WriteEventAsync(
        eventOutput, new ListenFailed(requestedPort, "The proxy port must be a number from 1 to 65535."), shutdown.Token);
    return 2;
}

using var proxyListener = new TcpListener(IPAddress.Loopback, requestedPort);
try
{
    proxyListener.Start();
    await app.StartAsync(shutdown.Token);
}
catch (Exception exception) when (exception is IOException or SocketException or AddressInUseException)
{
    ProxyLog.ListenFailed(logger, requestedPort, exception.GetType().FullName);
    await ProxyFraming.WriteEventAsync(
        eventOutput, new ListenFailed(requestedPort, DescribeListenFailure(exception, requestedPort)), shutdown.Token);
    return 1;
}

endpoints.ProxyPort = ((IPEndPoint)proxyListener.LocalEndpoint).Port;
endpoints.SamplePort = sampleListener!.IPEndPoint!.Port;
await using var rules = new RuleHost(outbox.Enqueue, Path.Combine(captureFolder, "rules"), logger);
var throttling = new ThrottlePolicy(logger);
var forwarder = new HttpForwarder(outbox, endpoints, inspection, rules, throttling, logger);
var server = new ProxySocketServer(proxyListener, forwarder, logger);
var resender = new RequestResender(forwarder, outbox, captureFolder, logger);
var serving = server.RunAsync(shutdown.Token);
var runningRules = rules.RunAsync(shutdown.Token);
try
{
    ProxyLog.Listening(logger, endpoints.ProxyPort, endpoints.SamplePort);
    await ProxyFraming.WriteEventAsync(
        eventOutput, new ProxyListening(endpoints.ProxyPort, endpoints.SamplePort), shutdown.Token);
    await ProxyFraming.WriteEventAsync(eventOutput, new RecordingChanged(outbox.IsRecording), shutdown.Token);
    await ProxyFraming.WriteEventAsync(eventOutput, inspection.Initialize(), shutdown.Token);

    // Closing stdin stops the child even if the desktop process exits unexpectedly.
    var commands = ReadCommandsAsync(shutdown.Token);
    var reporting = ReportEventsAsync(shutdown.Token);
    var completed = await Task.WhenAny(commands, reporting, serving);
    if (completed != reporting)
    {
        if (completed == commands)
        {
            await commands;
            ProxyLog.Stopping(logger, "the desktop closed its channel");
        }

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
    try
    {
        await serving;
        await resender.WhenStoppedAsync();
        await runningRules;
    }
    catch (SocketException exception)
    {
        ProxyLog.ListenFailed(logger, endpoints.ProxyPort, exception.GetType().FullName);
    }
    finally
    {
        await app.StopAsync();
        if (givenCaptureFolder is null)
        {
            CaptureFolder.TryDelete(captureFolder);
        }
    }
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
            case ConfigureRules configure:
                // Compiling takes a while; the rules host loads scripts in order without holding up other commands.
                rules.Configure(configure.Script);
                break;
            case SetRuleBodyLimit limit:
                rules.SetBodyLimit(limit.Mebibytes);
                break;
            case ResendRequest resend:
                resender.Start(resend, cancellationToken);
                break;
            case ConfigureThrottling throttle:
                throttling.Configure(throttle);
                break;
        }
    }
}

async Task ReportEventsAsync(CancellationToken cancellationToken)
{
    await foreach (var message in outbox.ReadAllAsync(cancellationToken))
    {
        if (EventFrames.Serialize(message) is not { } payload)
        {
            ProxyLog.EventTooLarge(logger, message.GetType().Name);
            continue;
        }

        if (message is CapturesDropped dropped)
        {
            ProxyLog.CapturesDropped(logger, dropped.Count);
        }

        await ProxyFraming.WritePayloadAsync(eventOutput, payload, cancellationToken);
    }
}
