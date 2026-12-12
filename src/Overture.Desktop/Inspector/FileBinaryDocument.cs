using AvaloniaHex.Document;
using Microsoft.Win32.SafeHandles;

namespace Overture.Desktop.Inspector;

/// <summary>
/// A read-only view of a body file for the hex view, which reads only the rows on screen, so bodies of any size
/// open at once. The file stays deletable while it is shown.
/// </summary>
internal sealed class FileBinaryDocument : IBinaryDocument
{
    private readonly SafeFileHandle _file;

    public FileBinaryDocument(string path, long length)
    {
        _file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Length = (ulong)Math.Max(0, length);
        ValidRanges = new BitRangeUnion([new BitRange(0, Length)]).AsReadOnly();
    }

    // The captured bytes never change, so there is nothing to raise.
    public event EventHandler<BinaryDocumentChange>? Changed
    {
        add { }
        remove { }
    }

    public ulong Length { get; }

    public bool IsReadOnly => true;

    public bool CanInsert => false;

    public bool CanRemove => false;

    public IReadOnlyBitRangeUnion ValidRanges { get; }

    public void ReadBytes(ulong offset, Span<byte> buffer)
    {
        var available = (int)Math.Min((ulong)buffer.Length, Length - Math.Min(offset, Length));
        var read = 0;
        while (read < available)
        {
            var count = RandomAccess.Read(_file, buffer[read..available], (long)offset + read);
            if (count == 0)
            {
                break;
            }

            read += count;
        }

        buffer[read..].Clear();
    }

    public void WriteBytes(ulong offset, ReadOnlySpan<byte> buffer)
    {
        throw new InvalidOperationException("Captured bytes can't be changed.");
    }

    public void InsertBytes(ulong offset, ReadOnlySpan<byte> buffer)
    {
        throw new InvalidOperationException("Captured bytes can't be changed.");
    }

    public void RemoveBytes(ulong offset, ulong length)
    {
        throw new InvalidOperationException("Captured bytes can't be changed.");
    }

    public void Flush()
    {
    }

    public void Dispose()
    {
        _file.Dispose();
    }
}
