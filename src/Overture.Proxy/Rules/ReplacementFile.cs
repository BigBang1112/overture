namespace Overture.Proxy.Rules;

/// <summary>
/// A replacement body the rules worker wrote to a file because it was too long to send inline. Holding one keeps the
/// file; disposing it deletes the file.
/// </summary>
internal sealed class ReplacementFile : IDisposable
{
    private ReplacementFile(FileStream file, int length)
    {
        File = file;
        Length = length;
    }

    public FileStream File { get; }

    public int Length { get; }

    /// <summary>Takes over the file at <paramref name="path"/> if it holds exactly <paramref name="length"/> bytes.</summary>
    /// <returns>The file, or <see langword="null"/> after deleting whatever is there.</returns>
    public static ReplacementFile? TryOpen(string path, int length)
    {
        FileStream? file = null;
        try
        {
            file = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.ReadWrite,
                Share = FileShare.Read | FileShare.Delete,
                Options = FileOptions.DeleteOnClose | FileOptions.Asynchronous,
                BufferSize = 0
            });
            if (length < 0 || RandomAccess.GetLength(file.SafeFileHandle) != length)
            {
                return null;
            }

            var opened = new ReplacementFile(file, length);
            // The replacement owns it now.
            file = null;
            return opened;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Delete(path);
            return null;
        }
        finally
        {
            file?.Dispose();
        }
    }

    /// <summary>Deletes a replacement file nobody will take over, if there is one.</summary>
    public static void Delete(string path)
    {
        try
        {
            System.IO.File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The worker's folder goes, with anything left in it, when the worker exits.
        }
    }

    public void Dispose()
    {
        File.Dispose();
    }
}
