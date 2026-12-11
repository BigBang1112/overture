using System.Buffers.Binary;
using System.Text.Json;

namespace Overture.Contracts;

public static class ProxyFraming
{
    private const int MaxFrameSize = 64 * 1024;
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    public static async ValueTask<ProxyEvent?> ReadAsync(Stream stream, CancellationToken cancellationToken)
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
            throw new EndOfStreamException("The proxy event header was incomplete.");
        }

        var length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length is <= 0 or > MaxFrameSize)
        {
            throw new InvalidDataException("The proxy event size was invalid.");
        }

        var payload = new byte[length];
        await stream.ReadExactlyAsync(payload, cancellationToken);

        return JsonSerializer.Deserialize<ProxyEvent>(payload, SerializerOptions)
            ?? throw new InvalidDataException("The proxy event was empty.");
    }

    public static async ValueTask WriteAsync(Stream stream, ProxyEvent message, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(message, SerializerOptions);
        if (payload.Length > MaxFrameSize)
        {
            throw new InvalidDataException("The proxy event exceeded the frame size limit.");
        }

        var header = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32BigEndian(header, payload.Length);

        await stream.WriteAsync(header, cancellationToken);
        await stream.WriteAsync(payload, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }
}
