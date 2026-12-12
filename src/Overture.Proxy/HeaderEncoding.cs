using System.Text;

namespace Overture.Proxy;

/// <summary>
/// Keeps header values byte for byte as the client or server sent them. Latin-1 maps every byte to one character
/// and back, so non-ASCII values, such as UTF-8 text some clients put in User-Agent, pass through unchanged instead
/// of being rejected by Kestrel or by HttpClient.
/// </summary>
internal static class HeaderEncoding
{
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);

    public static Encoding Transparent => Encoding.Latin1;

    public static Encoding ForKestrel(string headerName)
    {
        return Transparent;
    }

    public static Encoding ForHandler(string headerName, HttpRequestMessage request)
    {
        return Transparent;
    }

    /// <summary>Shows a value carried as Latin-1 the way it was meant: as UTF-8 when its bytes are valid UTF-8.</summary>
    public static string ForDisplay(string value)
    {
        if (Ascii.IsValid(value) || value.Any(character => character > '\u00FF'))
        {
            return value;
        }

        try
        {
            return StrictUtf8.GetString(Transparent.GetBytes(value));
        }
        catch (DecoderFallbackException)
        {
            return value;
        }
    }
}
