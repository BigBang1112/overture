using System.Buffers.Binary;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Overture.Contracts.Ipc.Commands;
using Overture.Contracts.Ipc.Events;

namespace Overture.Contracts.Ipc;

/// <summary>Length-prefixed JSON frames for the stdin/stdout channel between Overture processes.</summary>
public static class ProxyFraming
{
    public const int MaxFrameSize = 1024 * 1024;

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        // Frames stay between Overture processes and are never embedded in HTML, so non-ASCII text
        // can stay unescaped instead of growing sixfold.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };

    public static byte[] SerializeEvent(ProxyEvent message)
    {
        return JsonSerializer.SerializeToUtf8Bytes(message, SerializerOptions);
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
        return WritePayloadAsync(stream, JsonSerializer.SerializeToUtf8Bytes(message, SerializerOptions), cancellationToken);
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

        return JsonSerializer.Deserialize<TMessage>(payload, SerializerOptions)
            ?? throw new InvalidDataException("The frame was empty.");
    }
}
