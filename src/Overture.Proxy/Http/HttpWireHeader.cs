using System.Text;
using Overture.Contracts.Captures;

namespace Overture.Proxy.Http;

internal sealed record HttpWireHeader(string Name, string Value, byte[] Raw)
{
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);

    public static HttpWireHeader Parse(byte[] raw)
    {
        var line = HttpPipe.WithoutLineEnding(raw);
        var colon = line.IndexOf((byte)':');
        if (colon <= 0 || !IsToken(line[..colon]) || HasInvalidValueBytes(line[(colon + 1)..]))
        {
            var excerpt = Encoding.Latin1.GetString(line[..Math.Min(120, line.Length)]);
            throw new HttpWireException($"Invalid HTTP header line: {excerpt}");
        }

        return new HttpWireHeader(
            Encoding.ASCII.GetString(line[..colon]), Encoding.Latin1.GetString(line[(colon + 1)..]).Trim(' ', '\t'), raw);
    }

    public CapturedHeader ToCapture()
    {
        var value = HttpPipe.WithoutLineEnding(Raw.AsSpan(Name.Length + 1));
        try
        {
            return new CapturedHeader(Name, StrictUtf8.GetString(value).Trim(' ', '\t'));
        }
        catch (DecoderFallbackException)
        {
            return new CapturedHeader(Name, Value);
        }
    }

    public static bool IsToken(ReadOnlySpan<byte> value)
    {
        foreach (var character in value)
        {
            if (!(character is >= (byte)'0' and <= (byte)'9' or >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z') &&
                !"!#$%&'*+-.^`_|~"u8.Contains(character))
            {
                return false;
            }
        }

        return !value.IsEmpty;
    }

    public static bool HasInvalidValueBytes(ReadOnlySpan<byte> value)
    {
        foreach (var character in value)
        {
            if (character is < 32 and not (byte)'\t' or 127)
            {
                return true;
            }
        }

        return false;
    }
}
