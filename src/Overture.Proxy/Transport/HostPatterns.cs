namespace Overture.Proxy.Transport;

/// <summary>Host names and <c>*.domain</c> patterns, as users list hosts in settings.</summary>
internal static class HostPatterns
{
    public static string Normalize(string pattern)
    {
        return pattern.Trim().TrimEnd('.').ToLowerInvariant();
    }

    /// <summary>
    /// Whether <paramref name="host"/> is the pattern's host or, for <c>*.domain</c>, any host under the domain.
    /// </summary>
    public static bool Matches(string pattern, string host)
    {
        host = host.TrimEnd('.');
        return pattern.StartsWith("*.", StringComparison.Ordinal)
            ? host.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase)
            : string.Equals(pattern, host, StringComparison.OrdinalIgnoreCase);
    }
}
