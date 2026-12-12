using System.Buffers.Binary;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Overture.Contracts.Ipc.Commands;
using Overture.Contracts.Ipc.Events;

namespace Overture.Contracts.Ipc;

/// <summary>Length-prefixed JSON frames for the channels between Overture processes.</summary>
public static class ProxyFraming
{
    public const int MaxFrameSize = 1024 * 1024;

    private static readonly JsonSerializerOptions SerializerOptions = CreateOptions();

    public static byte[] SerializeEvent(ProxyEvent message)
    {
        return JsonSerializer.SerializeToUtf8Bytes(message, TypeInfo<ProxyEvent>());
    }

    public static ValueTask<ProxyEvent?> ReadEventAsync(Stream stream, CancellationToken cancellationToken)
    {
        return ReadAsync<ProxyEvent>(stream, cancellationToken);
    }

    public static ValueTask WriteEventAsync(Stream stream, ProxyEvent message, CancellationToken cancellationToken)
    {
        return WritePayloadAsync(stream, SerializeEvent(message), cancellationToken);
    }

    public static ValueTask<ProxyCommand?> ReadCommandAsync(Stream stream, CancellationToken cancellationToken)
    {
        return ReadAsync<ProxyCommand>(stream, cancellationToken);
    }

    public static ValueTask WriteCommandAsync(Stream stream, ProxyCommand message, CancellationToken cancellationToken)
    {
        return WriteAsync(stream, message, cancellationToken);
    }

    /// <summary>Writes one frame; <typeparamref name="TMessage"/> is the polymorphic base type of the channel.</summary>
    public static ValueTask WriteAsync<TMessage>(Stream stream, TMessage message, CancellationToken cancellationToken)
        where TMessage : class
    {
        return WritePayloadAsync(stream, JsonSerializer.SerializeToUtf8Bytes(message, TypeInfo<TMessage>()), cancellationToken);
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
    public static async ValueTask<TMessage?> ReadAsync<TMessage>(Stream stream, CancellationToken cancellationToken)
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

        return JsonSerializer.Deserialize(payload, TypeInfo<TMessage>())
            ?? throw new InvalidDataException("The frame was empty.");
    }

    /// <summary>A message as a JSON element, written the way the channels write it.</summary>
    public static JsonElement ToJsonElement<TMessage>(TMessage message)
    {
        return JsonSerializer.SerializeToElement(message, TypeInfo<TMessage>());
    }

    /// <summary>The generated serializer for a channel's base type, listed in <see cref="ProxyJsonContext"/>.</summary>
    private static JsonTypeInfo<TMessage> TypeInfo<TMessage>()
    {
        return (JsonTypeInfo<TMessage>)SerializerOptions.GetTypeInfo(typeof(TMessage));
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            // Frames stay between Overture processes and are never embedded in HTML, so non-ASCII text
            // can stay unescaped instead of growing sixfold.
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            TypeInfoResolver = ProxyJsonContext.Default
        };
        options.MakeReadOnly();
        return options;
    }
}
