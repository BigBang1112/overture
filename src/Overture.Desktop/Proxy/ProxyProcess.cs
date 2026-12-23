using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Overture.Contracts;
using Overture.Contracts.Ipc;
using Overture.Contracts.Ipc.Commands;
using Overture.Contracts.Ipc.Events;

namespace Overture.Desktop.Proxy;

internal sealed class ProxyProcess : IAsyncDisposable
{
    private const int MaxDiagnosticLineLength = 16 * 1024;
    private readonly Process _process;
    private readonly ILogger _logger;
    private readonly Action<string> _diagnostics;
    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private readonly Task _diagnosticsPump;
    private int _unstructuredLines;

    /// <param name="logger">Receives the desktop's own diagnostics about the child process.</param>
    /// <param name="diagnostics">Receives the proxy's structured JSON log lines from stderr.</param>
    /// <param name="port">The loopback port to listen on; 0 picks any free port, which only tests use.</param>
    /// <param name="data">The data folder the proxy shares with the desktop, where it keeps its certificate authority.</param>
    /// <param name="captureFolder">
    /// Where the proxy writes captured bodies; the caller removes it. Without one, the proxy uses its own folder and
    /// removes it when it exits.
    /// </param>
    public ProxyProcess(
        ILogger logger,
        Action<string> diagnostics,
        int port,
        DataFolder data,
        string? captureFolder = null)
    {
        _logger = logger;
        _diagnostics = diagnostics;
        CaptureFolder = captureFolder;
        var executable = OperatingSystem.IsWindows() ? "Overture.Proxy.exe" : "Overture.Proxy";
        var startInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(AppContext.BaseDirectory, executable),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8
        };
        startInfo.ArgumentList.Add(ProxyPort.Option);
        startInfo.ArgumentList.Add(port.ToString(CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add(DataFolder.Option);
        startInfo.ArgumentList.Add(data.Root);
        if (captureFolder is not null)
        {
            startInfo.ArgumentList.Add(Contracts.CaptureFolder.Option);
            startInfo.ArgumentList.Add(captureFolder);
        }

        _process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not launch the proxy host.");
        DesktopLog.ProxyStarted(logger, _process.Id);
        _diagnosticsPump = PumpDiagnosticsAsync();
    }

    /// <summary>Reads events until the proxy exits.</summary>
    /// <param name="receive">Called with each event, including those the proxy sends while it stops.</param>
    /// <param name="cancellationToken">Stops the proxy; this then returns once it has exited.</param>
    public async Task ReadEventsAsync(Action<ProxyEvent> receive, CancellationToken cancellationToken)
    {
        var reading = ReadUntilClosedAsync(receive);
        try
        {
            await reading.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // While it stops, the proxy still reports how the exchanges it cut short ended.
            await StopAsync();
            try
            {
                await reading;
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or JsonException)
            {
                // The proxy took too long and was ended in the middle of an event.
                DesktopLog.ProxyChannelFailed(_logger, exception.GetType().FullName);
            }
        }
    }

    /// <summary>The folder for captured bodies given at start, or null when the proxy chose its own.</summary>
    public string? CaptureFolder { get; }

    public async Task SendAsync(ProxyCommand command, CancellationToken cancellationToken)
    {
        await _commandGate.WaitAsync(cancellationToken);
        try
        {
            await ProxyChannel.WriteCommandAsync(_process.StandardInput.BaseStream, command, cancellationToken);
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await StopAsync();

            // The pump was started by this instance's constructor and ends when the child's stderr closes.
#pragma warning disable VSTHRD003
            await _diagnosticsPump;
#pragma warning restore VSTHRD003
            DesktopLog.ProxyExited(_logger, _process.ExitCode);
            if (_unstructuredLines > 0)
            {
                DesktopLog.UnstructuredProxyOutput(_logger, _unstructuredLines);
            }
        }
        finally
        {
            _process.Dispose();
            _commandGate.Dispose();
        }
    }

    private static bool IsJsonObject(string line)
    {
        if (line.Length > MaxDiagnosticLineLength || !line.StartsWith('{'))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(line);
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private async Task ReadUntilClosedAsync(Action<ProxyEvent> receive)
    {
        var output = _process.StandardOutput.BaseStream;
        while (true)
        {
            var message = await ProxyChannel.ReadEventAsync(output, CancellationToken.None);
            if (message is null)
            {
                break;
            }

            receive(message);
        }
    }

    private async Task PumpDiagnosticsAsync()
    {
        // Runs off the UI thread; the proxy's stderr must keep draining or the child would block on writes.
        await Task.Yield();
        var error = _process.StandardError;
        while (true)
        {
            var line = await error.ReadLineAsync();
            if (line is null)
            {
                break;
            }

            // Only the proxy's own JSON lines are kept. Anything else, such as a runtime crash report, can
            // contain exception messages with captured URLs.
            if (IsJsonObject(line))
            {
                _diagnostics(line);
            }
            else if (line.Length > 0)
            {
                _unstructuredLines++;
            }
        }
    }

    private async Task StopAsync()
    {
        if (!_process.HasExited)
        {
            await _commandGate.WaitAsync();
            try
            {
                _process.StandardInput.BaseStream.Close();
            }
            finally
            {
                _commandGate.Release();
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try
            {
                await _process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                try
                {
                    _process.Kill();
                }
                catch (InvalidOperationException) when (_process.HasExited)
                {
                }

                await _process.WaitForExitAsync();
            }
        }
    }
}
