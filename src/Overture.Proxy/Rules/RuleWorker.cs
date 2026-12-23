using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Overture.Contracts.Ipc;
using Overture.Contracts.Ipc.Worker;

namespace Overture.Proxy.Rules;

/// <summary>
/// One rules worker process, its framed stdin/stdout channel, and its folder for replacement bodies too long to send
/// inline; see <see cref="ReplacementFiles"/>.
/// </summary>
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

    /// <param name="bodyFolder">The folder in which the worker gets a folder of its own for replacement bodies.</param>
    public RuleWorker(ILogger logger, string bodyFolder)
    {
        _logger = logger;
        ReplacementFolder = Path.Combine(bodyFolder, $"worker-{Guid.NewGuid():N}");
        Directory.CreateDirectory(ReplacementFolder);
        var executable = OperatingSystem.IsWindows() ? "Overture.Scripting.Worker.exe" : "Overture.Scripting.Worker";
        var startInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(AppContext.BaseDirectory, executable),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = { ReplacementFiles.FolderOption, ReplacementFolder }
        };

        _process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not launch the rules worker.");
        ProxyLog.RuleWorkerStarted(logger, _process.Id);
        _reading = ReadRepliesAsync();
        _draining = DrainErrorsAsync();
    }

    /// <summary>Where this worker writes replacement bodies; deleted when it exits.</summary>
    public string ReplacementFolder { get; }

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
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Either this call gives up first, and the reader discards the reply, or the reply came first and is
            // discarded here.
            if (!call.TrySetCanceled(cancellationToken) && call.Task.IsCompletedSuccessfully)
            {
                Discard(await call.Task);
            }

            throw;
        }
        finally
        {
            _calls.TryRemove(id, out _);
        }
    }

    /// <summary>Takes over the replacement file a call's reply names.</summary>
    /// <returns>The file, or <see langword="null"/> if it is missing or does not have the length the reply gives.</returns>
    public ReplacementFile? OpenReplacement(RuleCompleted completed)
    {
        return completed.FileBodyLength is not null
            ? ReplacementFile.TryOpen(ReplacementFiles.PathFor(ReplacementFolder, completed.CallId), completed.FileBodyLength.Value)
            : null;
    }

    /// <summary>Deletes the replacement file a reply names, for a reply that won't be used.</summary>
    public void Discard(RuleCompleted completed)
    {
        if (completed.FileBodyLength is not null)
        {
            ReplacementFile.Delete(ReplacementFiles.PathFor(ReplacementFolder, completed.CallId));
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
            DeleteReplacementFolder();
        }
    }

    private void DeleteReplacementFolder()
    {
        try
        {
            // Replacements written for calls that timed out or were abandoned.
            Directory.Delete(ReplacementFolder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The proxy removes its capture folder, which holds this one, when it exits.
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
            await WorkerChannel.WriteCommandAsync(_process.StandardInput.BaseStream, command, cancellationToken);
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
            while (true)
            {
                var reply = await WorkerChannel.ReadReplyAsync(output, CancellationToken.None);
                if (reply is null)
                {
                    break;
                }

                switch (reply)
                {
                    case ScriptLoaded loaded:
                        Volatile.Read(ref _load)?.TrySetResult(loaded);
                        break;
                    case RuleCompleted completed:
                        if (!_calls.TryGetValue(completed.CallId, out var call) || !call.TrySetResult(completed))
                        {
                            // A late reply to a call that gave up.
                            Discard(completed);
                        }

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
