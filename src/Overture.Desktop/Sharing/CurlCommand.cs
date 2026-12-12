using System.Collections.Frozen;
using System.Text;
using Overture.Contracts.Captures;
using Overture.Desktop.Inspector;

namespace Overture.Desktop.Sharing;

/// <summary>Writes a captured request as a curl command for a POSIX shell such as bash or zsh.</summary>
internal static class CurlCommand
{
    /// <summary>Headers curl sets itself, or that describe the connection to Overture rather than the request.</summary>
    private static readonly FrozenSet<string> SkippedHeaders = FrozenSet.Create(
        StringComparer.OrdinalIgnoreCase,
        "Host", "Content-Length", "Connection", "Proxy-Connection", "Keep-Alive", "Transfer-Encoding", "TE", "Upgrade",
        "Proxy-Authorization");

    /// <param name="body">The request body as text. Bodies without text are left out.</param>
    public static string Build(CapturedExchange capture, DecodedBody body)
    {
        var hasBody = body.Text is { Length: > 0 };
        var arguments = new List<string> { "curl " + Quote(capture.Url) };
        if (string.Equals(capture.Method, "HEAD", StringComparison.Ordinal))
        {
            arguments.Add("--head");
        }
        else if (!string.Equals(capture.Method, hasBody ? "POST" : "GET", StringComparison.Ordinal))
        {
            arguments.Add("-X " + Quote(capture.Method));
        }

        var compressed = false;
        foreach (var header in capture.RequestHeaders)
        {
            if (SkippedHeaders.Contains(header.Name))
            {
                continue;
            }

            // curl asks for and decodes compressed responses itself with --compressed.
            if (string.Equals(header.Name, "Accept-Encoding", StringComparison.OrdinalIgnoreCase))
            {
                compressed = true;
                continue;
            }

            // The body is copied decoded, so it no longer has the encoding the client sent.
            if (hasBody && string.Equals(header.Name, "Content-Encoding", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // curl sends a header with an empty value only when written with a semicolon.
            arguments.Add("-H " + Quote(header.Value.Length == 0 ? header.Name + ";" : $"{header.Name}: {header.Value}"));
        }

        if (compressed)
        {
            arguments.Add("--compressed");
        }

        if (hasBody)
        {
            arguments.Add("--data-raw " + Quote(body.Text!));
        }

        return string.Join(" \\\n  ", arguments);
    }

    /// <summary>Quotes text for a POSIX shell, where nothing inside single quotes is special.</summary>
    public static string Quote(string text)
    {
        if (text.Length > 0 && text.All(character => char.IsAsciiLetterOrDigit(character) || "-_./:".Contains(character)))
        {
            return text;
        }

        return new StringBuilder(text.Length + 2).Append('\'').Append(text.Replace("'", "'\\''")).Append('\'').ToString();
    }
}
