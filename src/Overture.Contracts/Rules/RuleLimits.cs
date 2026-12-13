using System.Globalization;

namespace Overture.Contracts.Rules;

public static class RuleLimits
{
    public const int BytesPerMiB = 1024 * 1024;

    /// <summary>The body limit, in MiB, until the user picks another.</summary>
    public const int DefaultBodyMiB = 16;

    /// <summary>The largest body limit the user can pick, in MiB.</summary>
    public const int MaxBodyMiB = 64;

    public const int DefaultBodyLimit = DefaultBodyMiB * BytesPerMiB;

    /// <summary>
    /// Bodies up to this length travel inline in the frames between the proxy and the rules worker. Larger bodies, and
    /// larger replacements, go through temporary files, so they never have to fit in a frame, and smaller ones never
    /// touch the disk.
    /// </summary>
    public const int InlineBodyLength = 256 * 1024;

    /// <summary>Whether <paramref name="mebibytes"/> is a body limit the user can pick.</summary>
    public static bool IsValidBodyLimit(int mebibytes) => mebibytes is >= 1 and <= MaxBodyMiB;

    /// <summary>A limit in bytes the way the inspector shows sizes, such as "16 MB" or "256 KB".</summary>
    public static string Describe(int bytes)
    {
        return bytes % BytesPerMiB == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{bytes / BytesPerMiB} MB")
            : string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024} KB");
    }
}
