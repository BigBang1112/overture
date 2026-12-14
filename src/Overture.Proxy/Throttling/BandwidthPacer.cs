using System.Diagnostics;

namespace Overture.Proxy.Throttling;

/// <summary>
/// A simulated link of a fixed speed, shared by every connection it limits: each write waits until the link would
/// have carried it, so connections together get no more than the rate.
/// </summary>
internal sealed class BandwidthPacer
{
    private readonly Lock _gate = new();
    private readonly double _ticksPerByte;

    /// <summary>When the link has carried everything written so far, as a <see cref="Stopwatch"/> timestamp.</summary>
    private long _free;

    public BandwidthPacer(int kbps)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(kbps);
        var bytesPerSecond = kbps * 125.0;
        _ticksPerByte = Stopwatch.Frequency / bytesPerSecond;
        // About 50 ms of data at a time, so a slow link trickles instead of stalling and then bursting.
        ChunkSize = (int)Math.Clamp(bytesPerSecond / 20, 256, 64 * 1024);
    }

    /// <summary>The most bytes to write at once.</summary>
    public int ChunkSize { get; }

    /// <summary>Books the link for <paramref name="bytes"/> and returns how long to wait before writing them.</summary>
    public TimeSpan Reserve(int bytes)
    {
        return Reserve(bytes, Stopwatch.GetTimestamp());
    }

    /// <param name="now">The current <see cref="Stopwatch"/> timestamp.</param>
    internal TimeSpan Reserve(int bytes, long now)
    {
        lock (_gate)
        {
            // An idle link saves up no credit, so it never bursts above the rate.
            _free = Math.Max(now, _free) + (long)(bytes * _ticksPerByte);
            return Stopwatch.GetElapsedTime(now, _free);
        }
    }
}
