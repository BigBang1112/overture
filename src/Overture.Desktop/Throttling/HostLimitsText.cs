using System.Globalization;
using System.Text;
using Overture.Contracts.Throttling;

namespace Overture.Desktop.Throttling;

/// <summary>
/// Host limits as the user types them, one host per line: <c>api.example.com latency=2000 down=400 up=100</c>. A host
/// with no limits stays at full speed.
/// </summary>
internal static class HostLimitsText
{
    public static string Format(IEnumerable<HostLimits> hosts)
    {
        return string.Join('\n', hosts.Select(Format));
    }

    public static string Format(HostLimits rule)
    {
        var line = new StringBuilder(rule.Host);
        var limits = rule.Limits;
        if (limits.LatencyMilliseconds > 0)
        {
            line.Append(CultureInfo.InvariantCulture, $" latency={limits.LatencyMilliseconds}");
        }

        if (limits.DownloadKbps > 0)
        {
            line.Append(CultureInfo.InvariantCulture, $" down={limits.DownloadKbps}");
        }

        if (limits.UploadKbps > 0)
        {
            line.Append(CultureInfo.InvariantCulture, $" up={limits.UploadKbps}");
        }

        return line.ToString();
    }

    /// <summary>Reads the lines, or returns <see langword="null"/> and why for the first line that can't be read.</summary>
    public static IReadOnlyList<HostLimits>? Parse(string text, out string? error)
    {
        var rules = new List<HostLimits>();
        var lines = text.Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var words = lines[index].Split([' ', '\t', '\r'], StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0)
            {
                continue;
            }

            var prefix = $"Line {index + 1}: ";
            var host = words[0].TrimEnd('.').ToLowerInvariant();
            if (!IsHostPattern(host))
            {
                error = $"{prefix}“{words[0]}” is not a host name or *.domain pattern.";
                return null;
            }

            var limits = NetworkLimits.None;
            foreach (var word in words.Skip(1))
            {
                var separator = word.IndexOf('=', StringComparison.Ordinal);
                var name = separator < 0 ? word : word[..separator];
                var value = separator < 0 ? string.Empty : word[(separator + 1)..];
                switch (name.ToLowerInvariant())
                {
                    case "latency" when TryParseLimit(value, NetworkLimits.MaxLatencyMilliseconds, out var latency):
                        limits = limits with { LatencyMilliseconds = latency };
                        break;
                    case "down" when TryParseLimit(value, NetworkLimits.MaxKbps, out var down):
                        limits = limits with { DownloadKbps = down };
                        break;
                    case "up" when TryParseLimit(value, NetworkLimits.MaxKbps, out var up):
                        limits = limits with { UploadKbps = up };
                        break;
                    case "latency":
                        error = prefix + LatencyError("latency");
                        return null;
                    case "down" or "up":
                        error = prefix + SpeedError(name.ToLowerInvariant());
                        return null;
                    default:
                        error = $"{prefix}“{word}” is not latency=, down=, or up=.";
                        return null;
                }
            }

            rules.Add(new HostLimits(host, limits));
        }

        error = null;
        return rules;
    }

    /// <summary>Reads a limit typed in a box or after an equals sign; blank or 0 means no limit.</summary>
    public static bool TryParseLimit(string text, int max, out int value)
    {
        text = text.Trim();
        if (text.Length == 0)
        {
            value = 0;
            return true;
        }

        return int.TryParse(text, NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value) &&
            value >= 0 && value <= max;
    }

    public static string LatencyError(string name)
    {
        return string.Create(CultureInfo.InvariantCulture,
            $"{name} must be a whole number of milliseconds, up to {NetworkLimits.MaxLatencyMilliseconds:N0}.");
    }

    public static string SpeedError(string name)
    {
        return string.Create(CultureInfo.InvariantCulture,
            $"{name} must be a whole number of kbit/s, up to {NetworkLimits.MaxKbps:N0}.");
    }

    public static bool IsHostPattern(string host)
    {
        var name = host.StartsWith("*.", StringComparison.Ordinal) ? host[2..] : host;
        return name.Length > 0 && Uri.CheckHostName(name) != UriHostNameType.Unknown;
    }
}
