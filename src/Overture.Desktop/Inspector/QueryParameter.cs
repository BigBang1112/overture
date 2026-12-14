namespace Overture.Desktop.Inspector;

/// <summary>One parameter from a URL's query string, decoded.</summary>
internal sealed record QueryParameter(string Name, string Value)
{
    /// <summary>
    /// Reads the parameters in a URL's query string, in order and with repeats, decoding percent escapes and
    /// <c>+</c> as a space. A parameter without <c>=</c> has an empty value.
    /// </summary>
    public static IReadOnlyList<QueryParameter> Parse(string url)
    {
        // A question mark in the fragment doesn't start a query.
        var end = url.IndexOf('#', StringComparison.Ordinal);
        if (end < 0)
        {
            end = url.Length;
        }

        var start = url.IndexOf('?', 0, end);
        if (start < 0)
        {
            return [];
        }

        var query = url[(start + 1)..end];
        var parameters = new List<QueryParameter>();
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=', StringComparison.Ordinal);
            parameters.Add(equals < 0
                ? new QueryParameter(Decode(pair), string.Empty)
                : new QueryParameter(Decode(pair[..equals]), Decode(pair[(equals + 1)..])));
        }

        return parameters;
    }

    private static string Decode(string text)
    {
        return Uri.UnescapeDataString(text.Replace('+', ' '));
    }
}
