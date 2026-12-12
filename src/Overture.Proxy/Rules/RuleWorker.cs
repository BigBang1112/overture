using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Overture.Contracts.Ipc;
using Overture.Contracts.Ipc.Worker;

namespace Overture.Proxy.Rules;

/// <summary>One rules worker process and its framed stdin/stdout channel.</summary>
internal sealed class RuleWorker : IAsyncDisposable
{
    private readonly Process _process;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<RuleCompleted>> _calls = new();
    private readonly Task _reading;
    private readonly Task _draining;
    private TaskCompletionSource<ScriptLoaded>? _load;
    private long _nextCallId;

    public RuleWorker(ILogger logger)
    {
        _logger = logger;
        var executable = OperatingSystem.IsWindows() ? "Overture.Scripting.exe" : "Overture.Scripting";
        var startInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(AppContext.BaseDirectory, executable),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        _process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not launch the rules worker.");
        ProxyLog.RuleWorkerStarted(logger, _process.Id);
        _reading = ReadRepliesAsync();
        _draining = DrainErrorsAsync();
    }

    /// <summary>Whether the worker's channel has closed, usually because the process exited.</summary>
    public bool HasExited => _reading.IsCompleted;

    /// <summary>Compiles a script in the worker, which keeps its previous script if this one fails.</summary>
    public async Task<ScriptLoaded> LoadAsync(int version, string source, CancellationToken cancellationToken)
    {
        var load = new TaskCompletionSource<ScriptLoaded>(TaskCreationOptions.RunContinuationsAsynchronously);
        Volatile.Write(ref _load, load);
        ThrowIfExited();
        await WriteAsync(new LoadScript(version, source), cancellationToken);
        return await load.Task.WaitAsync(cancellationToken);
    }

    /// <summary>Runs a rule. A reply that arrives after cancellation is discarded.</summary>
    /// <param name="createCall">Creates the command for the call id it is given.</param>
    /// <exception cref="IOException">The worker exited or its channel failed.</exception>
    public async Task<RuleCompleted> RunAsync(Func<long, WorkerCommand> createCall, CancellationToken cancellationToken)
    {
        var id = Interlocked.Increment(ref _nextCallId);
        var call = new TaskCompletionSource<RuleCompleted>(TaskCreationOptions.RunContinuationsAsynchronously);
        _calls[id] = call;
        try
        {
            ThrowIfExited();
            await WriteAsync(createCall(id), cancellationToken);
            return await call.Task.WaitAsync(cancellationToken);
        }
        finally
        {
            _calls.TryRemove(id, out _);
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!_process.HasExited)
            {
                await _writeGate.WaitAsync();
                try
                {
                    _process.StandardInput.BaseStream.Close();
                }
                finally
                {
                    _writeGate.Release();
                }

                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try
                {
                    await _process.WaitForExitAsync(timeout.Token);
                }
                catch (OperationCanceledException) when (timeout.IsCancellationRequested)
                {
                    // A rule that never returns keeps the worker busy; it is not a sandbox, so stop it outright.
                    Kill();
                    await _process.WaitForExitAsync();
                }
            }

            // Both were started by this instance's constructor and end when the worker's pipes close.
#pragma warning disable VSTHRD003
            await Task.WhenAll(_reading, _draining);
#pragma warning restore VSTHRD003
            ProxyLog.RuleWorkerExited(_logger, _process.ExitCode);
        }
        finally
        {
            _process.Dispose();
            _writeGate.Dispose();
        }
    }

    private void Kill()
    {
        try
        {
            _process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) when (_process.HasExited)
        {
        }
    }

    private void ThrowIfExited()
    {
        if (HasExited)
        {
            throw new IOException("The rules worker has exited.");
        }
    }

    private async Task WriteAsync(WorkerCommand command, CancellationToken cancellationToken)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await ProxyFraming.WriteAsync(_process.StandardInput.BaseStream, command, cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task ReadRepliesAsync()
    {
        // Runs off the caller's thread for as long as the worker's stdout stays open.
        await Task.Yield();
        try
        {
            var output = _process.StandardOutput.BaseStream;
            while (await ProxyFraming.ReadAsync<WorkerReply>(output, CancellationToken.None) is { } reply)
            {
                switch (reply)
                {
                    case ScriptLoaded loaded:
                        Volatile.Read(ref _load)?.TrySetResult(loaded);
                        break;
                    case RuleCompleted completed when _calls.TryGetValue(completed.CallId, out var call):
                        call.TrySetResult(completed);
                        break;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or JsonException)
        {
            ProxyLog.RuleWorkerChannelFailed(_logger, exception.GetType().FullName);
        }
        finally
        {
            var exited = new IOException("The rules worker exited.");
            Volatile.Read(ref _load)?.TrySetException(exited);
            foreach (var call in _calls.Values)
            {
                call.TrySetException(exited);
            }
        }
    }

    private async Task DrainErrorsAsync()
    {
        // Scripts can write to stderr, and anything there can quote captured data, so it is drained unread.
        await Task.Yield();
        try
        {
            await _process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        }
        catch (IOException)
        {
        }
    }
}
