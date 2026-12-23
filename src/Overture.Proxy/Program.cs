using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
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

// Diagnostics go to stderr as JSON lines; stdout carries only protocol frames.
using var loggerFactory = LoggerFactory.Create(logging =>
{
    logging.AddJsonConsole(options =>
    {
        options.TimestampFormat = "O";
        options.UseUtcTimestamp = true;
    });
    logging.Services.Configure<ConsoleLoggerOptions>(options =>
    {
        options.LogToStandardErrorThreshold = LogLevel.Trace;
        // Logging must never hold up forwarding.
        options.QueueFullMode = ConsoleLoggerQueueFullMode.DropWrite;
        options.MaxQueueLength = 1024;
    });
    logging.AddFilter<ConsoleLoggerProvider>("Microsoft", LogLevel.None);
    logging.AddFilter<ConsoleLoggerProvider>("System", LogLevel.None);
});
var logger = loggerFactory.CreateLogger("Overture.Proxy");

// The desktop names its data folder, and the folder for captured bodies, which it removes; a proxy started on its own
// uses and removes its own.
var data = DataFolder.FromArguments(args);
var givenCaptureFolder = CaptureFolder.FromArguments(args);
var captureFolder = givenCaptureFolder ??
    Path.Combine(data.Captures, $"proxy-{Environment.ProcessId}-{Guid.NewGuid():N}");
var outbox = new CaptureOutbox(captureFolder);
var portIsValid = ProxyPort.TryParseArguments(args, out var requestedPort);
var endpoints = new ProxyEndpoints();
using var inspection = new InspectionPolicy(loggerFactory.CreateLogger<InspectionPolicy>(), data.CertificateAuthority);

// Ctrl+C, or the system asking the proxy to end, stops it the way closing its input does: in order, cleaning up.
using var shutdown = new CancellationTokenSource();
using var interrupted = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
using var terminated = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
using var parentInput = Console.OpenStandardInput();
using var eventOutput = Console.OpenStandardOutput();
if (!portIsValid)
{
    await ProxyChannel.WriteEventAsync(
        eventOutput, new ListenFailed(requestedPort, "The proxy port must be a number from 1 to 65535."), shutdown.Token);
    return 2;
}

using var proxyListener = new TcpListener(IPAddress.Loopback, requestedPort);
using var sampleListener = new TcpListener(IPAddress.Loopback, 0);
try
{
    proxyListener.Start();
    sampleListener.Start();
}
catch (SocketException exception)
{
    ProxyLog.ListenFailed(logger, requestedPort, exception.GetType().FullName);
    await ProxyChannel.WriteEventAsync(
        eventOutput, new ListenFailed(requestedPort, DescribeListenFailure(exception, requestedPort)), shutdown.Token);
    return 1;
}

var sample = new SampleServer(sampleListener);
endpoints.ProxyPort = ((IPEndPoint)proxyListener.LocalEndpoint).Port;
endpoints.SamplePort = sample.Port;
await using var rules = new RuleHost(outbox.Enqueue, Path.Combine(captureFolder, "rules"), logger);
var throttling = new ThrottlePolicy(logger);
var forwarder = new HttpForwarder(outbox, endpoints, inspection, rules, throttling, logger);
var server = new ProxySocketServer(proxyListener, forwarder, logger);
var resender = new RequestResender(forwarder, outbox, captureFolder, logger);
var serving = server.RunAsync(shutdown.Token);
var sampling = sample.RunAsync(shutdown.Token);
var runningRules = rules.RunAsync(shutdown.Token);
var reporting = Task.CompletedTask;
try
{
    ProxyLog.Listening(logger, endpoints.ProxyPort, endpoints.SamplePort);
    await ProxyChannel.WriteEventAsync(
        eventOutput, new ProxyListening(endpoints.ProxyPort, endpoints.SamplePort), shutdown.Token);
    await ProxyChannel.WriteEventAsync(eventOutput, new RecordingChanged(outbox.IsRecording), shutdown.Token);
    await ProxyChannel.WriteEventAsync(eventOutput, inspection.Initialize(), shutdown.Token);

    // Closing stdin stops the child even if the desktop process exits unexpectedly.
    var commands = ReadCommandsAsync(shutdown.Token);
    reporting = ReportEventsAsync();
    if (await Task.WhenAny(commands, reporting, serving) == commands)
    {
        await commands;
        ProxyLog.Stopping(logger, "the desktop closed its channel");
    }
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
        await sampling;
        await resender.WhenStoppedAsync();
        await runningRules;
    }
    catch (SocketException exception)
    {
        ProxyLog.ListenFailed(logger, endpoints.ProxyPort, exception.GetType().FullName);
    }
    finally
    {
        await FinishReportingAsync();
        if (givenCaptureFolder is null)
        {
            CaptureFolder.TryDelete(captureFolder);
        }
    }
}

return 0;

static string DescribeListenFailure(SocketException exception, int port)
{
    return exception.SocketErrorCode == SocketError.AddressAlreadyInUse
        ? $"Port {port} is already in use by another program. Close it, or choose another port for Overture."
        : $"Overture could not listen on port {port}. The system may reserve it, or it may need administrator " +
          "rights. Choose another port.";
}

void Stop(PosixSignalContext context)
{
    // Overture ends the process itself, once it has stopped.
    context.Cancel = true;
    shutdown.Cancel();
}

async Task ReadCommandsAsync(CancellationToken cancellationToken)
{
    while (true)
    {
        var command = await ProxyChannel.ReadCommandAsync(parentInput, cancellationToken);
        if (command is null)
        {
            break;
        }

        switch (command)
        {
            case SetRecording setRecording:
                outbox.SetRecording(setRecording.IsRecording);
                ProxyLog.RecordingChanged(logger, setRecording.IsRecording ? "resumed" : "paused");
                break;
            case ConfigureInspection configure:
                outbox.Enqueue(inspection.Configure(
                    configure.Enabled, configure.ExcludedHosts, configure.InvalidCertificateHosts));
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

// Sends how the exchanges that stopping cut short ended. Called once nothing captures any more.
async Task FinishReportingAsync()
{
    outbox.Complete();
    try
    {
        // A desktop that no longer reads must not keep the proxy running.
        await reporting.WaitAsync(TimeSpan.FromSeconds(2));
    }
    catch (Exception exception) when (exception is IOException or InvalidDataException or TimeoutException)
    {
        ProxyLog.ChannelFailed(logger, exception.GetType().FullName);
    }
}

// Not canceled by the shutdown, which would cut an event off halfway; it ends when the outbox does.
async Task ReportEventsAsync()
{
    await foreach (var message in outbox.ReadAllAsync())
    {
        var payload = EventFrames.Serialize(message);
        if (payload is null)
        {
            ProxyLog.EventTooLarge(logger, message.GetType().Name);
            continue;
        }

        if (message is CapturesDropped dropped)
        {
            ProxyLog.CapturesDropped(logger, dropped.Count);
        }

        await IpcFraming.WritePayloadAsync(eventOutput, payload, CancellationToken.None);
    }
}
