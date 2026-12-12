using System.IO.Pipelines;

namespace Overture.Proxy;

/// <summary>Pipes over a decrypted stream, so Kestrel's HTTP layer can read requests from inside a TLS tunnel.</summary>
internal sealed class StreamDuplexPipe(Stream stream) : IDuplexPipe
{
    public PipeReader Input { get; } = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));

    public PipeWriter Output { get; } = PipeWriter.Create(stream, new StreamPipeWriterOptions(leaveOpen: true));
}
