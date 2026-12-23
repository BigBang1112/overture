using System.Collections.Frozen;
using System.Text;

namespace Overture.Desktop.Sharing;

/// <summary>
/// Decides which header, query, form, JSON, and XML names hold secrets, from the words they are made of. Names are compared
/// without case or separators, so <c>access_token</c>, <c>accessToken</c>, and <c>Access-Token</c> are the same.
/// </summary>
internal sealed class SecretNames
{
    /// <summary>Text that marks a secret anywhere in a name, as in <c>refresh_token</c> or <c>newPassword</c>.</summary>
    private static readonly string[] SecretParts =
    [
        "token", "secret", "password", "passwd", "passphrase", "credential", "apikey", "accesskey", "privatekey",
        "signature", "authorization", "sessionid", "cookie"
    ];

    /// <summary>Whole words that mark a secret, too short to look for inside other words.</summary>
    private static readonly FrozenSet<string> SecretWords = FrozenSet.Create(
        StringComparer.Ordinal, "auth", "session", "sid", "pwd", "pass", "pin", "otp", "sig", "jwt", "bearer", "csrf", "xsrf");

    /// <summary>Whole words that mark a secret in headers, queries, and forms, but are too common in JSON and XML.</summary>
    private static readonly FrozenSet<string> KeyWords = FrozenSet.Create(StringComparer.Ordinal, "key");

    /// <summary>Whole words that mark a secret in queries and forms, such as an OAuth <c>code</c>.</summary>
    private static readonly FrozenSet<string> QueryWords = FrozenSet.Create(StringComparer.Ordinal, "code");

    /// <summary>Whole names that mark a secret in XML, where <c>&lt;p&gt;</c> is a short form of password.</summary>
    private static readonly FrozenSet<string> XmlNames = FrozenSet.Create(StringComparer.Ordinal, "p");

    private readonly FrozenSet<string> _extra;

    /// <param name="extra">More names to treat as secret, matched in full without case or separators.</param>
    public SecretNames(IEnumerable<string>? extra = null)
    {
        _extra = (extra ?? []).Select(Normalize).Where(name => name.Length > 0).ToFrozenSet(StringComparer.Ordinal);
    }

    public static SecretNames BuiltIn { get; } = new();

    public bool IsSecret(string name, NameContext context)
    {
        var normalized = Normalize(name);
        if (normalized.Length == 0)
        {
            return false;
        }

        if (_extra.Contains(normalized) || (context == NameContext.Xml && XmlNames.Contains(normalized)))
        {
            return true;
        }

        // CORS headers name other headers, such as Authorization, and hold no secret themselves.
        if (context == NameContext.Header && normalized.StartsWith("accesscontrol", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var part in SecretParts)
        {
            if (normalized.Contains(part, StringComparison.Ordinal))
            {
                return true;
            }
        }

        foreach (var word in Words(name))
        {
            if (SecretWords.Contains(word) ||
                (context is NameContext.Header or NameContext.Query && KeyWords.Contains(word)) ||
                (context == NameContext.Query && QueryWords.Contains(word)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The name in lowercase letters and digits only.</summary>
    public static string Normalize(string name)
    {
        var normalized = new StringBuilder(name.Length);
        foreach (var character in name)
        {
            if (char.IsLetterOrDigit(character))
            {
                normalized.Append(char.ToLowerInvariant(character));
            }
        }

        return normalized.ToString();
    }

    /// <summary>The words of a name split at separators and at lowercase-to-uppercase changes, in lowercase.</summary>
    public static IEnumerable<string> Words(string name)
    {
        var word = new StringBuilder();
        for (var index = 0; index < name.Length; index++)
        {
            var character = name[index];
            if (!char.IsLetterOrDigit(character))
            {
                if (word.Length > 0)
                {
                    yield return word.ToString();
                    word.Clear();
                }

                continue;
            }

            if (char.IsUpper(character) && word.Length > 0 && index > 0 && char.IsLower(name[index - 1]))
            {
                yield return word.ToString();
                word.Clear();
            }

            word.Append(char.ToLowerInvariant(character));
        }

        if (word.Length > 0)
        {
            yield return word.ToString();
        }
    }
}
