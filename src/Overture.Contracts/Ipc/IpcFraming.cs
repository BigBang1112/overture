using System.Buffers.Binary;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Overture.Contracts.Ipc;

/// <summary>
/// Length-prefixed JSON frames, the format of every channel between Overture processes. Each channel has its own
/// serializers, so a program includes only those of the channels it uses: see <see cref="ProxyChannel"/>,
/// <see cref="Worker.WorkerChannel"/> and <see cref="Agents.AgentChannel"/>.
/// </summary>
public static class IpcFraming
{
    public const int MaxFrameSize = 1024 * 1024;

    /// <summary>Options for one channel's generated serializers.</summary>
    public static JsonSerializerOptions CreateOptions(IJsonTypeInfoResolver serializers)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            // Frames stay between Overture processes and are never embedded in HTML, so non-ASCII text
            // can stay unescaped instead of growing sixfold.
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            TypeInfoResolver = serializers
        };
        options.MakeReadOnly();
        return options;
    }

    /// <summary>The serializer for <typeparamref name="TMessage"/> from a channel's options.</summary>
    public static JsonTypeInfo<TMessage> TypeInfo<TMessage>(JsonSerializerOptions options)
    {
        return (JsonTypeInfo<TMessage>)options.GetTypeInfo(typeof(TMessage));
    }

    /// <summary>Writes one frame; <typeparamref name="TMessage"/> is the polymorphic base type of the channel.</summary>
    public static ValueTask WriteAsync<TMessage>(
        Stream stream, TMessage message, JsonTypeInfo<TMessage> type, CancellationToken cancellationToken)
    {
        return WritePayloadAsync(stream, JsonSerializer.SerializeToUtf8Bytes(message, type), cancellationToken);
    }

    public static async ValueTask WritePayloadAsync(Stream stream, byte[] payload, CancellationToken cancellationToken)
    {
        if (payload.Length > MaxFrameSize)
        {
            throw new InvalidDataException("The frame exceeded the size limit.");
        }

        var header = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32BigEndian(header, payload.Length);

        await stream.WriteAsync(header, cancellationToken);
        await stream.WriteAsync(payload, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    /// <summary>Reads one frame, or returns <see langword="null"/> when the stream ends between frames.</summary>
    public static async ValueTask<TMessage?> ReadAsync<TMessage>(
        Stream stream, JsonTypeInfo<TMessage> type, CancellationToken cancellationToken)
        where TMessage : class
    {
        var header = new byte[sizeof(int)];
        var bytesRead = await stream.ReadAtLeastAsync(
            header, header.Length, throwOnEndOfStream: false, cancellationToken);

        if (bytesRead == 0)
        {
            return null;
        }

        if (bytesRead != header.Length)
        {
            throw new EndOfStreamException("The frame header was incomplete.");
        }

        var length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length is <= 0 or > MaxFrameSize)
        {
            throw new InvalidDataException("The frame size was invalid.");
        }

        var payload = new byte[length];
        await stream.ReadExactlyAsync(payload, cancellationToken);

        return JsonSerializer.Deserialize(payload, type) ?? throw new InvalidDataException("The frame was empty.");
    }
}
