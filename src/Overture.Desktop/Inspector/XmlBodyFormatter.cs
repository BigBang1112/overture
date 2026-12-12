using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Overture.Desktop.Inspector;

internal static class XmlBodyFormatter
{
    private static readonly Encoding Utf32BigEndian = new UTF32Encoding(bigEndian: true, byteOrderMark: true);
    private static readonly XmlReaderSettings ReaderSettings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null
    };

    public static XmlBodyPreview? Inspect(ReadOnlySpan<byte> bytes, Encoding fallback, bool declaredXml, bool hasCharset)
    {
        var encoding = DetectEncoding(bytes, fallback, hasCharset);
        if (bytes.StartsWith(encoding.Preamble))
        {
            bytes = bytes[encoding.Preamble.Length..];
        }

        if (!declaredXml)
        {
            var start = encoding.GetString(bytes[..Math.Min(bytes.Length, 512)]);
            if (!start.AsSpan().TrimStart().StartsWith("<", StringComparison.Ordinal))
            {
                return null;
            }
        }

        var text = encoding.GetString(bytes);
        if (LoadDocument(text) is { } document && bytes.SequenceEqual(encoding.GetBytes(text)))
        {
            return new XmlBodyPreview(text, Format(document));
        }

        // A complete XML document can be followed by application data. Stop reading at the
        // root's closing tag, before the parser tries to interpret those bytes as XML.
        if (FindRootEnd(text) is { } end)
        {
            var root = text[..end];
            var prefix = encoding.GetBytes(root);
            if (bytes.StartsWith(prefix) && prefix.Length < bytes.Length && LoadDocument(root) is { } rootDocument)
            {
                var trailing = bytes[prefix.Length..];
                var trailingText = encoding.GetString(trailing);
                if (IsLosslessText(trailing, trailingText, encoding))
                {
                    return new XmlBodyPreview(text, Format(rootDocument), trailingText);
                }

                var hex = FormatHex(trailing);
                return new XmlBodyPreview(root + "\n\n[Trailing data (hex)]\n" + hex, Format(rootDocument), hex, TrailingDataIsHex: true);
            }
        }

        // For an explicitly XML payload, leave invalid or incomplete XML available in Raw.
        if (!declaredXml)
        {
            return null;
        }

        var raw = IsLosslessText(bytes, text, encoding) ? text : "[Body (hex)]\n" + FormatHex(bytes);
        return new XmlBodyPreview(raw, null);
    }

    private static Encoding DetectEncoding(ReadOnlySpan<byte> bytes, Encoding fallback, bool hasCharset)
    {
        if (bytes.StartsWith(Encoding.UTF32.Preamble) || bytes.StartsWith("<\0\0\0"u8))
        {
            return Encoding.UTF32;
        }

        if (bytes.StartsWith(Utf32BigEndian.Preamble) || bytes.StartsWith("\0\0\0<"u8))
        {
            return Utf32BigEndian;
        }

        if (bytes.StartsWith(Encoding.Unicode.Preamble) || bytes.StartsWith("<\0"u8))
        {
            return Encoding.Unicode;
        }

        if (bytes.StartsWith(Encoding.BigEndianUnicode.Preamble) || bytes.StartsWith("\0<"u8))
        {
            return Encoding.BigEndianUnicode;
        }

        if (bytes.StartsWith(Encoding.UTF8.Preamble))
        {
            return Encoding.UTF8;
        }

        if (!hasCharset && bytes.StartsWith("<?xml "u8))
        {
            using var source = new StringReader(Encoding.ASCII.GetString(bytes[..Math.Min(bytes.Length, 512)]));
            using var reader = XmlReader.Create(source, ReaderSettings);
            try
            {
                if (reader.Read() && reader.NodeType == XmlNodeType.XmlDeclaration && reader.GetAttribute("encoding") is { } name)
                {
                    return Encoding.GetEncoding(name);
                }
            }
            catch (Exception exception) when (exception is XmlException or ArgumentException)
            {
                // Keep the HTTP/default encoding if the declaration is missing, invalid, or unsupported.
            }
        }

        return fallback;
    }

    private static XDocument? LoadDocument(string text)
    {
        using var source = new StringReader(text);
        using var reader = XmlReader.Create(source, ReaderSettings);
        try
        {
            return XDocument.Load(reader);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static int? FindRootEnd(string text)
    {
        using var source = new StringReader(text);
        using var reader = XmlReader.Create(source, ReaderSettings);
        try
        {
            while (reader.Read())
            {
                if (reader.Depth == 0 &&
                    (reader.NodeType == XmlNodeType.EndElement || (reader.NodeType == XmlNodeType.Element && reader.IsEmptyElement)))
                {
                    return FindTagEnd(text, (IXmlLineInfo)reader);
                }
            }
        }
        catch (XmlException)
        {
        }

        return null;
    }

    private static int? FindTagEnd(string text, IXmlLineInfo location)
    {
        var start = 0;
        for (var line = 1; line < location.LineNumber; line++)
        {
            var newline = text.AsSpan(start).IndexOfAny('\r', '\n');
            if (newline < 0)
            {
                return null;
            }

            start += newline + 1;
            if (text[start - 1] == '\r' && start < text.Length && text[start] == '\n')
            {
                start++;
            }
        }

        var quote = '\0';
        for (var index = start + location.LinePosition - 1; index < text.Length; index++)
        {
            var character = text[index];
            if (quote != '\0')
            {
                if (character == quote)
                {
                    quote = '\0';
                }
            }
            else if (character is '\'' or '"')
            {
                quote = character;
            }
            else if (character == '>')
            {
                return index + 1;
            }
        }

        return null;
    }

    private static string Format(XDocument document)
    {
        return document.Declaration is { } declaration
            ? $"{declaration}{Environment.NewLine}{document}"
            : document.ToString();
    }

    private static bool IsLosslessText(ReadOnlySpan<byte> bytes, string text, Encoding encoding)
    {
        return !text.Any(character => char.IsControl(character) && character is not ('\r' or '\n' or '\t')) &&
            bytes.SequenceEqual(encoding.GetBytes(text));
    }

    private static string FormatHex(ReadOnlySpan<byte> bytes)
    {
        const string digits = "0123456789ABCDEF";
        var hex = new StringBuilder(bytes.Length * 3);
        for (var index = 0; index < bytes.Length; index++)
        {
            if (index > 0)
            {
                hex.Append(index % 16 == 0 ? '\n' : ' ');
            }

            var value = bytes[index];
            hex.Append(digits[value >> 4]).Append(digits[value & 15]);
        }

        return hex.ToString();
    }
}
