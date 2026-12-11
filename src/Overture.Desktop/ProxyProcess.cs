using System.Diagnostics;
using Overture.Contracts;

namespace Overture.Desktop;

internal sealed class ProxyProcess : IAsyncDisposable
{
    private readonly Process _process;

    public ProxyProcess()
    {
        var executable = OperatingSystem.IsWindows() ? "Overture.Proxy.exe" : "Overture.Proxy";
        var startInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(AppContext.BaseDirectory, executable),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true
        };

        _process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not launch the proxy host.");
    }

    public async Task ReadEventsAsync(Action<ProxyEvent> receive, CancellationToken cancellationToken)
    {
        var reading = ReadUntilClosedAsync(receive, cancellationToken);
        try
        {
            await reading.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // A redirected console pipe may not interrupt a read on cancellation.
            await StopAsync();
            await reading;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await StopAsync();
        }
        finally
        {
            _process.Dispose();
        }
    }

    private async Task ReadUntilClosedAsync(Action<ProxyEvent> receive, CancellationToken cancellationToken)
    {
        var output = _process.StandardOutput.BaseStream;
        while (!cancellationToken.IsCancellationRequested &&
               await ProxyFraming.ReadAsync(output, cancellationToken) is { } message)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                receive(message);
            }
        }
    }

    private async Task StopAsync()
    {
        if (_process.HasExited)
        {
            return;
        }

        _process.StandardInput.BaseStream.Close();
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
