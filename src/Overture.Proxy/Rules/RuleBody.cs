using System.Buffers;
using System.IO.Pipelines;
using Microsoft.Win32.SafeHandles;
using Overture.Contracts.Rules;
using Overture.Proxy.Capture;
using Overture.Proxy.Http;

namespace Overture.Proxy.Rules;

/// <summary>
/// A message body buffered so a rule can read and replace it. A body no longer than
/// <see cref="RuleLimits.InlineBodyLength"/> stays in memory and travels to the worker inline; a longer one goes to a
/// temporary file, deleted on disposal, that the worker reads, so bodies of several megabytes never pass through the
/// frames between the processes. The original is kept as it was, so it can be forwarded whatever the rule did.
/// </summary>
internal sealed class RuleBody : IDisposable
{
    private const int CopyBufferSize = 81920;

    private readonly FileStream? _originalFile;
    private readonly int _originalLength;
    private byte[]? _inlineOriginal;
    private byte[]? _inlineReplacement;
    private ReplacementFile? _fileReplacement;

    private RuleBody(FileStream? originalFile, int originalLength, int limit)
    {
        _originalFile = originalFile;
        _originalLength = originalLength;
        Limit = limit;
    }

    /// <summary>The largest replacement the rule can make, in bytes.</summary>
    public int Limit { get; }

    /// <summary>The original body, when it is short enough to send to the worker inline.</summary>
    public byte[]? InlineOriginal => _inlineOriginal;

    /// <summary>The file holding the original body, when it is too long to send inline.</summary>
    public string? OriginalPath => _originalFile?.Name;

    /// <summary>
    /// Prepares to buffer a body of <paramref name="length"/> bytes, creating a file in <paramref name="folder"/> only
    /// when the body is too long to send inline.
    /// </summary>
    /// <param name="length">The body's length, at most <paramref name="limit"/>.</param>
    /// <param name="failure">The type of the exception that kept the file from being created, if any.</param>
    /// <returns>The body, or <see langword="null"/> if its file could not be created.</returns>
    public static RuleBody? TryCreate(long length, string folder, int limit, out string? failure)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, limit);
        failure = null;
        if (length <= RuleLimits.InlineBodyLength)
        {
            return new RuleBody(null, (int)length, limit);
        }

        try
        {
            Directory.CreateDirectory(folder);
            var file = new FileStream(Path.Combine(folder, $"{Guid.NewGuid():N}.body"), new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.ReadWrite,
                // The worker reads it while the proxy holds it, and may still have it open when the proxy disposes it.
                Share = FileShare.Read | FileShare.Delete,
                Options = FileOptions.DeleteOnClose | FileOptions.Asynchronous,
                BufferSize = 0
            });
            return new RuleBody(file, (int)length, limit);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            failure = exception.GetType().FullName;
            return null;
        }
    }

    /// <summary>Reads the original body into memory or into its file.</summary>
    /// <exception cref="IOException">The body ended early, the connection failed, or the file could not be written.</exception>
    public async Task ReadAsync(PipeReader input, CancellationToken cancellationToken)
    {
        if (_originalFile is null)
        {
            using var buffer = new MemoryStream(_originalLength);
            await HttpPipe.CopyAsync(input, buffer, _originalLength, null, null, cancellationToken);
            _inlineOriginal = buffer.ToArray();
        }
        else
        {
            await HttpPipe.CopyAsync(input, _originalFile, _originalLength, null, null, cancellationToken);
        }
    }

    /// <summary>Forwards <paramref name="body"/> instead of the original.</summary>
    public void Replace(byte[] body)
    {
        _fileReplacement?.Dispose();
        _fileReplacement = null;
        _inlineReplacement = body;
    }

    /// <summary>Forwards the worker's replacement file instead of the original, and deletes it on disposal.</summary>
    public void Replace(ReplacementFile file)
    {
        _fileReplacement?.Dispose();
        _fileReplacement = file;
        _inlineReplacement = null;
    }

    /// <summary>Writes the body to forward, the replacement if there is one and otherwise the original.</summary>
    public async Task WriteToAsync(Stream output, BodyRecorder? recording, CancellationToken cancellationToken)
    {
        var replacement = _fileReplacement;
        var bytes = _inlineReplacement ?? _inlineOriginal;
        if (replacement is not null)
        {
            await CopyFromFileAsync(replacement.File.SafeFileHandle, replacement.Length, output, recording, cancellationToken);
        }
        else if (bytes is not null)
        {
            if (bytes.Length > 0)
            {
                await output.WriteAsync(bytes, cancellationToken);
                await output.FlushAsync(cancellationToken);
                recording?.Record(bytes);
            }
        }
        else if (_originalFile is not null)
        {
            await CopyFromFileAsync(_originalFile.SafeFileHandle, _originalLength, output, recording, cancellationToken);
        }

        recording?.Complete();
    }

    public void Dispose()
    {
        _originalFile?.Dispose();
        _fileReplacement?.Dispose();
    }

    /// <summary>Writes <paramref name="length"/> bytes of a file to <paramref name="output"/>, recording them.</summary>
    public static async Task CopyFromFileAsync(
        SafeFileHandle file, int length, Stream output, BodyRecorder? recording, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(Math.Min(CopyBufferSize, Math.Max(length, 1)));
        try
        {
            long offset = 0;
            while (offset < length)
            {
                var chunk = buffer.AsMemory(0, (int)Math.Min(buffer.Length, length - offset));
                var read = await RandomAccess.ReadAsync(file, chunk, offset, cancellationToken);
                if (read == 0)
                {
                    throw new EndOfStreamException("The buffered body is shorter than expected.");
                }

                await output.WriteAsync(chunk[..read], cancellationToken);
                recording?.Record(chunk.Span[..read]);
                offset += read;
            }

            await output.FlushAsync(cancellationToken);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
