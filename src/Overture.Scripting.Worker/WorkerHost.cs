using System.Threading.Channels;
using Overture.Contracts.Ipc;
using Overture.Contracts.Ipc.Worker;

namespace Overture.Scripting.Worker;

/// <summary>
/// Serves the proxy's commands. Scripts load one at a time, in order, while rules keep running concurrently on the
/// previous script, so a slow compile or slow top-level code never holds up requests.
/// </summary>
/// <param name="replacementFolder">The proxy's folder for this worker's replacement bodies, if it gave one.</param>
internal sealed class WorkerHost(Stream input, Stream output, string? replacementFolder = null) : IDisposable
{
    private static readonly TimeSpan ShutdownGrace = TimeSpan.FromSeconds(1);
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly Channel<LoadScript> _loads = Channel.CreateUnbounded<LoadScript>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });

    private readonly List<Task> _running = [];
    private volatile RuleScript? _script;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var loading = LoadScriptsAsync(cancellationToken);
        while (true)
        {
            var command = await WorkerChannel.ReadCommandAsync(input, cancellationToken);
            if (command is null)
            {
                break;
            }

            switch (command)
            {
                case LoadScript load:
                    _loads.Writer.TryWrite(load);
                    break;

                case RunRequestRule or RunResponseRule:
                    // A slow or stuck rule must not hold up other messages; the proxy restarts the worker if one hangs.
                    var current = _script;
                    _running.RemoveAll(task => task.IsCompleted);
                    _running.Add(Task.Run(() => ReplyAsync(current, command, cancellationToken), cancellationToken));
                    break;
            }
        }

        // The proxy closed the channel. Replies still pending would go nowhere, so don't wait for long.
        _loads.Writer.TryComplete();
        try
        {
            await Task.WhenAll([.. _running, loading]).WaitAsync(ShutdownGrace, cancellationToken);
        }
        catch (TimeoutException)
        {
        }
    }

    public void Dispose()
    {
        _writeGate.Dispose();
    }

    private async Task LoadScriptsAsync(CancellationToken cancellationToken)
    {
        // Off the command loop, which keeps dispatching rules while a script compiles.
        await Task.Yield();
        await foreach (var load in _loads.Reader.ReadAllAsync(cancellationToken))
        {
            var (script, reply) = await RuleScript.LoadAsync(load, cancellationToken);
            if (script is not null)
            {
                _script = script;
            }

            try
            {
                await WriteAsync(reply, cancellationToken);
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException)
            {
                return;
            }
        }
    }

    private async Task ReplyAsync(RuleScript? script, WorkerCommand command, CancellationToken cancellationToken)
    {
        var reply = (script, command) switch
        {
            ({ } loaded, RunRequestRule call) => loaded.RunRequest(call, replacementFolder),
            ({ } loaded, RunResponseRule call) => loaded.RunResponse(call, replacementFolder),
            (_, RunRequestRule call) => new RuleCompleted(call.CallId, 0, [], null, "No rules script is loaded."),
            (_, RunResponseRule call) => new RuleCompleted(call.CallId, 0, [], null, "No rules script is loaded."),
            _ => throw new ArgumentOutOfRangeException(nameof(command))
        };
        try
        {
            try
            {
                await WriteAsync(reply, cancellationToken);
            }
            catch (InvalidDataException)
            {
                // Too large for one frame, which is checked before anything is written. Say so at once, rather than
                // leave the proxy to time out and restart the worker.
                DeleteReplacement(reply);
                await WriteAsync(reply with
                {
                    Edits = [],
                    Body = null,
                    FileBodyLength = null,
                    Answer = null,
                    Error = $"The rule's changes are too large to send to Overture: more than " +
                        $"{IpcFraming.MaxFrameSize / (1024 * 1024)} MB of header edits, answer headers and " +
                        "error text."
                }, cancellationToken);
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // The proxy has gone away or given up on this call.
        }
    }

    private void DeleteReplacement(RuleCompleted reply)
    {
        if (reply.FileBodyLength is null || replacementFolder is null)
        {
            return;
        }

        try
        {
            File.Delete(ReplacementFiles.PathFor(replacementFolder, reply.CallId));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The proxy deletes the folder, with this file, when the worker exits.
        }
    }

    private async Task WriteAsync(WorkerReply reply, CancellationToken cancellationToken)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await WorkerChannel.WriteReplyAsync(output, reply, cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }
}
