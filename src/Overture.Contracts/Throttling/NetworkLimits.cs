using System.Globalization;
using System.Text.Json.Serialization;

namespace Overture.Contracts.Throttling;

/// <summary>
/// How much slower than the real network traffic should be. Zero means no limit.
/// </summary>
/// <param name="LatencyMilliseconds">A wait added to each request before it goes to the server.</param>
/// <param name="DownloadKbps">The most kilobits per second the server can send, shared by every connection.</param>
/// <param name="UploadKbps">The most kilobits per second clients can send, shared by every connection.</param>
public sealed record NetworkLimits(int LatencyMilliseconds, int DownloadKbps, int UploadKbps)
{
    /// <summary>Long enough to outlast any client's timeout.</summary>
    public const int MaxLatencyMilliseconds = 300_000;

    public const int MaxKbps = 10_000_000;

    public static NetworkLimits None { get; } = new(0, 0, 0);

    [JsonIgnore]
    public bool IsNone => LatencyMilliseconds == 0 && DownloadKbps == 0 && UploadKbps == 0;

    [JsonIgnore]
    public bool IsValid =>
        LatencyMilliseconds is >= 0 and <= MaxLatencyMilliseconds &&
        DownloadKbps is >= 0 and <= MaxKbps && UploadKbps is >= 0 and <= MaxKbps;

    /// <summary>Bytes per second for a rate in kilobits per second.</summary>
    public static int BytesPerSecond(int kbps)
    {
        return (int)Math.Min(int.MaxValue, kbps * 125L);
    }

    /// <summary>The limits in words, such as "2,000 ms latency · 400 kbit/s down".</summary>
    public string Describe()
    {
        var parts = new List<string>(3);
        if (LatencyMilliseconds > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{LatencyMilliseconds:N0} ms latency"));
        }

        if (DownloadKbps > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{DownloadKbps:N0} kbit/s down"));
        }

        if (UploadKbps > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{UploadKbps:N0} kbit/s up"));
        }

        return parts.Count == 0 ? "No limits" : string.Join(" · ", parts);
    }
}
