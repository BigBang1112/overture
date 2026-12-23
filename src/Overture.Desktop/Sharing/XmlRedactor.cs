using System.Buffers;
using System.Text;

namespace Overture.Desktop.Sharing;

/// <summary>
/// Redacts XML elements and attributes with secret-like names, including everything inside such an element. It scans
/// the text without parsing it, so the layout stays and XML cut short is redacted too.
/// </summary>
internal sealed class XmlRedactor(SecretNames names, string place, RedactionReport report)
{
    private const string CommentStart = "<!--";
    private const string CDataStart = "<![CDATA[";
    private const string CDataEnd = "]]>";

    private static readonly SearchValues<char> NameEnds = SearchValues.Create(" \t\r\n=/<>\"'");

    private readonly StringBuilder _output = new();

    /// <summary>The secret-like element the scan is inside, or null outside of one.</summary>
    private string? _secretName;

    /// <summary>How many elements are open from the secret-like one inward.</summary>
    private int _secretDepth;

    /// <summary>Whether text is XML by its media type or its start. HTML isn't, since its names mean other things.</summary>
    public static bool IsXml(string text, string? mediaType)
    {
        var start = text.AsSpan().TrimStart("\uFEFF \t\r\n");
        if (mediaType is "text/html" or "application/xhtml+xml" ||
            start.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase) ||
            start.StartsWith("<html", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return start is ['<', ..] ||
            mediaType is "application/xml" or "text/xml" ||
            mediaType?.EndsWith("+xml", StringComparison.Ordinal) == true;
    }

    public static string Redact(string text, SecretNames names, string place, RedactionReport report)
    {
        return new XmlRedactor(names, place, report).Redact(text);
    }

    private static int LengthThrough(ReadOnlySpan<char> text, string end)
    {
        var index = text.IndexOf(end, StringComparison.Ordinal);
        return index < 0 ? text.Length : index + end.Length;
    }

    /// <summary>The name without its namespace prefix.</summary>
    private static string LocalName(ReadOnlySpan<char> name)
    {
        return name[(name.LastIndexOf(':') + 1)..].ToString();
    }

    private static int NameLength(ReadOnlySpan<char> text)
    {
        var length = text.IndexOfAny(NameEnds);
        return length < 0 ? text.Length : length;
    }

    private string Redact(string text)
    {
        var rest = text.AsSpan();
        while (rest.Length > 0)
        {
            rest = rest[WriteNext(rest)..];
        }

        return _output.ToString();
    }

    /// <summary>Writes the tag, text, or other markup at the start of the text, and returns its length.</summary>
    private int WriteNext(ReadOnlySpan<char> text)
    {
        if (text.StartsWith(CDataStart, StringComparison.Ordinal))
        {
            return WriteCData(text);
        }

        if (text.StartsWith(CommentStart, StringComparison.Ordinal))
        {
            return Copy(text[..LengthThrough(text, "-->")]);
        }

        if (text is ['<', '?' or '!', ..])
        {
            return Copy(text[..LengthThrough(text, ">")]);
        }

        if (text is ['<', '/', ..])
        {
            CloseElement();
            return Copy(text[..LengthThrough(text, ">")]);
        }

        if (text is ['<', var first, ..] && (char.IsLetter(first) || first is '_' or ':'))
        {
            return WriteOpeningTag(text);
        }

        // A '<' that starts no markup is text too.
        var next = text[1..].IndexOf('<');
        var content = next < 0 ? text : text[..(next + 1)];
        WriteValue(content, _secretName);
        return content.Length;
    }

    private int WriteCData(ReadOnlySpan<char> text)
    {
        var content = text[CDataStart.Length..];
        var end = content.IndexOf(CDataEnd, StringComparison.Ordinal);
        if (end >= 0)
        {
            content = content[..end];
        }

        _output.Append(CDataStart);
        WriteValue(content, _secretName);
        if (end < 0)
        {
            return text.Length;
        }

        _output.Append(CDataEnd);
        return CDataStart.Length + content.Length + CDataEnd.Length;
    }

    private int WriteOpeningTag(ReadOnlySpan<char> text)
    {
        var position = 1 + NameLength(text[1..]);
        var element = LocalName(text[1..position]);
        var secretName = _secretName ?? (names.IsSecret(element, NameContext.Xml) ? element : null);
        Copy(text[..position]);

        var attribute = string.Empty;
        while (position < text.Length && text[position] != '<')
        {
            var rest = text[position..];
            if (rest[0] == '>')
            {
                if (text[position - 1] != '/')
                {
                    OpenElement(secretName);
                }

                return position + Copy(rest[..1]);
            }

            if (rest[0] is '"' or '\'')
            {
                position += WriteAttributeValue(rest, attribute, secretName);
                continue;
            }

            var length = NameLength(rest);
            if (length > 0)
            {
                attribute = rest[..length].ToString();
            }

            position += Copy(rest[..Math.Max(length, 1)]);
        }

        // The tag was cut short or isn't closed, so what follows may still belong to the element.
        OpenElement(secretName);
        return position;
    }

    /// <summary>Writes a quoted attribute value, and returns its length with the quotes.</summary>
    private int WriteAttributeValue(ReadOnlySpan<char> text, string attribute, string? secretElement)
    {
        var end = text[1..].IndexOf(text[0]);
        var value = end < 0 ? text[1..] : text.Slice(1, end);

        // Namespaces say what the names mean and hold no secret.
        var isNamespace = attribute == "xmlns" || attribute.StartsWith("xmlns:", StringComparison.Ordinal);
        var name = LocalName(attribute);
        var secretName = isNamespace ? null : secretElement ?? (names.IsSecret(name, NameContext.Xml) ? name : null);

        Copy(text[..1]);
        WriteValue(value, secretName);
        return 1 + value.Length + (end < 0 ? 0 : Copy(text[..1]));
    }

    private void OpenElement(string? secretName)
    {
        if (secretName is not null)
        {
            _secretName = secretName;
            _secretDepth++;
        }
    }

    private void CloseElement()
    {
        if (_secretName is not null && --_secretDepth == 0)
        {
            _secretName = null;
        }
    }

    private void WriteValue(ReadOnlySpan<char> value, string? secretName)
    {
        if (secretName is null || value.IsWhiteSpace())
        {
            _output.Append(value);
            return;
        }

        _output.Append(Redactor.Mask);
        report.Add(place, secretName);
    }

    private int Copy(ReadOnlySpan<char> text)
    {
        _output.Append(text);
        return text.Length;
    }
}
