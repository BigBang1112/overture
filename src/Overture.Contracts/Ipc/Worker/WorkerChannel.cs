using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Overture.Contracts.Ipc.Worker;

/// <summary>The rules worker's stdin and stdout: commands from the proxy, and replies back to it.</summary>
public static class WorkerChannel
{
    private static readonly JsonSerializerOptions Options = IpcFraming.CreateOptions(WorkerJsonContext.Default);
    private static readonly JsonTypeInfo<WorkerCommand> Commands = IpcFraming.TypeInfo<WorkerCommand>(Options);
    private static readonly JsonTypeInfo<WorkerReply> Replies = IpcFraming.TypeInfo<WorkerReply>(Options);

    public static ValueTask<WorkerCommand?> ReadCommandAsync(Stream stream, CancellationToken cancellationToken)
    {
        return IpcFraming.ReadAsync(stream, Commands, cancellationToken);
    }

    public static ValueTask WriteCommandAsync(Stream stream, WorkerCommand message, CancellationToken cancellationToken)
    {
        return IpcFraming.WriteAsync(stream, message, Commands, cancellationToken);
    }

    public static ValueTask<WorkerReply?> ReadReplyAsync(Stream stream, CancellationToken cancellationToken)
    {
        return IpcFraming.ReadAsync(stream, Replies, cancellationToken);
    }

    public static ValueTask WriteReplyAsync(Stream stream, WorkerReply message, CancellationToken cancellationToken)
    {
        return IpcFraming.WriteAsync(stream, message, Replies, cancellationToken);
    }
}
