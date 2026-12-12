using System.Text.RegularExpressions;

namespace Overture.Desktop.Sharing;

/// <summary>Finds secrets by their shape, such as JSON Web Tokens and well-known API key formats, in any text.</summary>
internal static partial class SecretValues
{
    private static readonly (Regex Pattern, string Label)[] Shapes =
    [
        (PrivateKey(), "private key"),
        (JsonWebToken(), "JSON Web Token"),
        (GitHubToken(), "GitHub token"),
        (ApiSecretKey(), "secret API key"),
        (AwsAccessKey(), "AWS access key"),
        (GoogleApiKey(), "Google API key"),
        (SlackToken(), "Slack token"),
        (PaymentKey(), "payment API key"),
        (AuthorizationCredentials(), "authorization credentials")
    ];

    /// <summary>Replaces each secret-shaped value in the text and reports what it found.</summary>
    public static string Redact(string text, string place, RedactionReport report)
    {
        foreach (var (pattern, label) in Shapes)
        {
            text = pattern.Replace(text, match =>
            {
                report.Add(place, label);

                // A scheme such as Bearer stays, so the reader still knows how the client authenticated.
                return match.Groups["keep"] is { Success: true } keep
                    ? keep.Value + Redactor.Mask
                    : Redactor.Mask;
            });
        }

        return text;
    }

    [GeneratedRegex(@"-----BEGIN [A-Z ]*PRIVATE KEY-----.*?(?:-----END [A-Z ]*PRIVATE KEY-----|\z)", RegexOptions.Singleline)]
    private static partial Regex PrivateKey();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_-]{4,}\.eyJ[A-Za-z0-9_-]{4,}\.[A-Za-z0-9_-]*")]
    private static partial Regex JsonWebToken();

    [GeneratedRegex(@"\b(?:gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,})")]
    private static partial Regex GitHubToken();

    [GeneratedRegex(@"\bsk-[A-Za-z0-9_-]{20,}")]
    private static partial Regex ApiSecretKey();

    [GeneratedRegex(@"\b(?:AKIA|ASIA)[0-9A-Z]{16}\b")]
    private static partial Regex AwsAccessKey();

    [GeneratedRegex(@"\bAIza[0-9A-Za-z_-]{35}")]
    private static partial Regex GoogleApiKey();

    [GeneratedRegex(@"\bxox[abprs]-[A-Za-z0-9-]{10,}")]
    private static partial Regex SlackToken();

    [GeneratedRegex(@"\b[rs]k_(?:live|test)_[A-Za-z0-9]{10,}")]
    private static partial Regex PaymentKey();

    /// <summary>A credential after its scheme, long and with a digit so that prose such as "Basic authentication" stays.</summary>
    [GeneratedRegex(@"(?<keep>\b(?:Bearer|Basic)\s+)(?=[A-Za-z0-9._~+/=-]*[0-9])[A-Za-z0-9._~+/=-]{16,}")]
    private static partial Regex AuthorizationCredentials();
}
