namespace Overture.Proxy.Http;

/// <summary>Decides from regular looks at a client's connection whether the client has left, and since when.</summary>
internal sealed class ClientWatch
{
    /// <summary>How many looks in a row must find the connection closed before the exchange ends.</summary>
    public const int LooksUntilGone = 4;

    private int _closedLooks;
    private TimeSpan _closedSince;

    /// <summary>When the client was first seen to have closed its side of the connection, once that is certain.</summary>
    public TimeSpan? LeftAt { get; private set; }

    /// <summary>Whether the client has been away long enough to give up on it.</summary>
    public bool IsGone => _closedLooks >= LooksUntilGone;

    /// <param name="seemsClosed">Whether the connection looks closed by the client.</param>
    /// <param name="isUploaded">
    /// Whether the whole request was read. Until then, reading it can empty the socket just as this look checks for
    /// unread bytes, which looks the same as a closed connection, so one look proves nothing.
    /// </param>
    /// <param name="elapsed">The time since the exchange started.</param>
    public void Look(bool seemsClosed, bool isUploaded, TimeSpan elapsed)
    {
        if (!seemsClosed)
        {
            _closedLooks = 0;
            return;
        }

        if (_closedLooks++ == 0)
        {
            _closedSince = elapsed;
        }

        if (isUploaded || IsGone)
        {
            LeftAt ??= _closedSince;
        }
    }
}
