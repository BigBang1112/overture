using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Overture.Contracts.Ipc;

namespace Overture.Contracts.Agents;

/// <summary>The messages on the <see cref="AgentPipe"/>: requests from the helper, and the desktop's replies.</summary>
public static class AgentChannel
{
    private static readonly JsonSerializerOptions Options = IpcFraming.CreateOptions(AgentJsonContext.Default);
    private static readonly JsonTypeInfo<AgentRequest> Requests = IpcFraming.TypeInfo<AgentRequest>(Options);
    private static readonly JsonTypeInfo<AgentReply> Replies = IpcFraming.TypeInfo<AgentReply>(Options);
    private static readonly JsonTypeInfo<AgentCaptureDetail> Captures = IpcFraming.TypeInfo<AgentCaptureDetail>(Options);

    public static ValueTask<AgentRequest?> ReadRequestAsync(Stream stream, CancellationToken cancellationToken)
    {
        return IpcFraming.ReadAsync(stream, Requests, cancellationToken);
    }

    public static ValueTask WriteRequestAsync(Stream stream, AgentRequest message, CancellationToken cancellationToken)
    {
        return IpcFraming.WriteAsync(stream, message, Requests, cancellationToken);
    }

    public static ValueTask<AgentReply?> ReadReplyAsync(Stream stream, CancellationToken cancellationToken)
    {
        return IpcFraming.ReadAsync(stream, Replies, cancellationToken);
    }

    public static ValueTask WriteReplyAsync(Stream stream, AgentReply message, CancellationToken cancellationToken)
    {
        return IpcFraming.WriteAsync(stream, message, Replies, cancellationToken);
    }

    /// <summary>A reply as JSON, written the way the pipe writes it.</summary>
    public static JsonElement ToJsonElement(AgentReply reply)
    {
        return JsonSerializer.SerializeToElement(reply, Replies);
    }

    /// <summary>A capture as JSON, written the way the pipe writes it.</summary>
    public static JsonElement ToJsonElement(AgentCaptureDetail capture)
    {
        return JsonSerializer.SerializeToElement(capture, Captures);
    }
}
