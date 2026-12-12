namespace Overture.Proxy;

/// <summary>Where <see cref="SchemeCaseNormalizer"/> is within the HTTP/1.1 messages a client sends.</summary>
internal enum RequestFramingState
{
    Method,
    Scheme,
    Head,
    Body,
    ChunkSize,
    ChunkData,
    ChunkDataEnd,
    Trailers,
    PassThrough
}
