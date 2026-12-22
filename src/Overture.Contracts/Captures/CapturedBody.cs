namespace Overture.Contracts.Captures;

/// <summary>
/// A request or response body. The proxy writes every byte to <paramref name="File"/> as it is transferred, so
/// snapshots stay small however large the body is.
/// </summary>
/// <param name="Length">The number of body bytes transferred so far, all of them in the file.</param>
/// <param name="IsComplete">Whether the body finished transferring, which makes <paramref name="Length"/> final.</param>
/// <param name="File">
/// The file holding the body as sent on the wire, still content-encoded; null while no bytes have arrived.
/// </param>
public sealed record CapturedBody(long Length, bool IsComplete, string? File = null)
{
    /// <summary>Whether writing the body to disk failed, so the file holds only part of it.</summary>
    public bool StorageFailed { get; init; }

    /// <summary>Whether the exchange ended before the body finished, so the rest will never arrive.</summary>
    public bool IsInterrupted { get; init; }

    /// <summary>
    /// Opens the body's file for reading while the proxy may still be writing it. Read at most
    /// <see cref="Length"/> bytes: that is what this snapshot describes.
    /// </summary>
    public FileStream? OpenRead()
    {
        return File is null
            ? null
            : new FileStream(
                File, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
    }
}
