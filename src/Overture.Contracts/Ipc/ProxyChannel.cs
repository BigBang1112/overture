using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Overture.Contracts.Ipc.Commands;
using Overture.Contracts.Ipc.Events;

namespace Overture.Contracts.Ipc;

/// <summary>The proxy's stdin and stdout: commands from the desktop, and events back to it.</summary>
public static class ProxyChannel
{
    private static readonly JsonSerializerOptions Options = IpcFraming.CreateOptions(ProxyJsonContext.Default);
    private static readonly JsonTypeInfo<ProxyEvent> Events = IpcFraming.TypeInfo<ProxyEvent>(Options);
    private static readonly JsonTypeInfo<ProxyCommand> Commands = IpcFraming.TypeInfo<ProxyCommand>(Options);

    /// <summary>An event's frame payload, so its size can be checked before it is written.</summary>
    public static byte[] SerializeEvent(ProxyEvent message)
    {
        return JsonSerializer.SerializeToUtf8Bytes(message, Events);
    }

    public static ValueTask<ProxyEvent?> ReadEventAsync(Stream stream, CancellationToken cancellationToken)
    {
        return IpcFraming.ReadAsync(stream, Events, cancellationToken);
    }

    public static ValueTask WriteEventAsync(Stream stream, ProxyEvent message, CancellationToken cancellationToken)
    {
        return IpcFraming.WriteAsync(stream, message, Events, cancellationToken);
    }

    public static ValueTask<ProxyCommand?> ReadCommandAsync(Stream stream, CancellationToken cancellationToken)
    {
        return IpcFraming.ReadAsync(stream, Commands, cancellationToken);
    }

    public static ValueTask WriteCommandAsync(Stream stream, ProxyCommand message, CancellationToken cancellationToken)
    {
        return IpcFraming.WriteAsync(stream, message, Commands, cancellationToken);
    }
}
