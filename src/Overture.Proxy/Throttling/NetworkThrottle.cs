using Overture.Contracts.Captures;
using Overture.Contracts.Throttling;

namespace Overture.Proxy.Throttling;

/// <summary>
/// One set of limits in effect, for one host pattern or for all hosts. Every exchange it applies to shares its
/// bandwidth, as connections share a real link.
/// </summary>
internal sealed class NetworkThrottle
{
    private readonly TimeSpan _latency;

    /// <param name="host">The host or <c>*.domain</c> pattern, or <see langword="null"/> for all hosts.</param>
    public NetworkThrottle(string? host, NetworkLimits limits)
    {
        Host = host;
        Limits = limits;
        _latency = TimeSpan.FromMilliseconds(limits.LatencyMilliseconds);
        Download = limits.DownloadKbps > 0 ? new BandwidthPacer(limits.DownloadKbps) : null;
        Upload = limits.UploadKbps > 0 ? new BandwidthPacer(limits.UploadKbps) : null;
        Captured = new CapturedThrottle(host, limits);
    }

    public string? Host { get; }

    public NetworkLimits Limits { get; }

    /// <summary>The limits as captures record them.</summary>
    public CapturedThrottle Captured { get; }

    /// <summary>The pace for what the server sends, or null for full speed.</summary>
    public BandwidthPacer? Download { get; }

    /// <summary>The pace for what the client sends, or null for full speed.</summary>
    public BandwidthPacer? Upload { get; }

    /// <summary>Waits out the latency, as a request would on a slow network before reaching the server.</summary>
    public Task WaitAsync(CancellationToken cancellationToken)
    {
        return _latency > TimeSpan.Zero ? Task.Delay(_latency, cancellationToken) : Task.CompletedTask;
    }
}
