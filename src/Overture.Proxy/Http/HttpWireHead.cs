using System.Buffers;
using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using Overture.Contracts.Captures;
using Overture.Contracts.Rules;

namespace Overture.Proxy.Http;

internal sealed class HttpWireHead
{
    /// <summary>The largest header section, start line included, that the proxy reads or a rule can produce.</summary>
    public const int MaxHeadBytes = 64 * 1024;
    private const int MaxStartLine = 16 * 1024;
    private const int MaxHeaders = 256;

    /// <summary>Fields that frame, route or manage the connection of a message, which rules cannot edit.</summary>
    private static readonly HashSet<string> ProtectedFields = new(
        ["Host", "Content-Length", "Transfer-Encoding", "Connection", "Proxy-Connection", "Keep-Alive", "Upgrade",
         "TE", "Trailer", "Expect", "Proxy-Authorization"],
        StringComparer.OrdinalIgnoreCase);

    private readonly byte[] _startLine;
    private readonly byte[] _blankLine;
    private readonly List<HttpWireHeader> _headers;
    private readonly HashSet<string> _connectionOptions;

    private HttpWireHead(byte[] startLine, byte[] blankLine, List<HttpWireHeader> headers)
    {
        _startLine = startLine;
        _blankLine = blankLine;
        _headers = headers;
        StartLine = Encoding.Latin1.GetString(HttpPipe.WithoutLineEnding(startLine));
        _connectionOptions = new HashSet<string>(
            Values("Connection").SelectMany(value => value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)),
            StringComparer.OrdinalIgnoreCase);

        if (_connectionOptions.Overlaps(["Content-Length", "Transfer-Encoding", "Host"]))
        {
            throw new HttpWireException("A Connection option cannot designate a message framing or routing header.");
        }

        var lengths = Values("Content-Length").ToArray();
        var codings = Values("Transfer-Encoding").ToArray();
        if (lengths.Length > 1 || (lengths.Length != 0 && codings.Length != 0))
        {
            throw new HttpWireException("The message has ambiguous body framing.");
        }

        if (lengths.Length == 1)
        {
            if (!long.TryParse(lengths[0], NumberStyles.None, CultureInfo.InvariantCulture, out var length))
            {
                throw new HttpWireException("Invalid Content-Length.");
            }

            ContentLength = length;
        }

        if (codings.Length != 0)
        {
            if (codings.Length != 1 || !string.Equals(codings[0], "chunked", StringComparison.OrdinalIgnoreCase))
            {
                throw new HttpWireException("The message uses an unsupported transfer coding.");
            }

            IsChunked = true;
        }
    }

    public string StartLine { get; }
    public long? ContentLength { get; }
    public bool IsChunked { get; }
    public bool RequestsUpgrade => _connectionOptions.Contains("upgrade") && Values("Upgrade").Any(value => value.Length > 0);

    public static async Task<HttpWireHead?> ReadAsync(PipeReader input, CancellationToken cancellationToken)
    {
        var start = await HttpPipe.ReadLineAsync(input, MaxStartLine, cancellationToken);
        if (start is null)
        {
            return null;
        }

        var remaining = MaxHeadBytes - start.Length;
        var headers = new List<HttpWireHeader>();
        while (true)
        {
            var line = await HttpPipe.ReadLineAsync(input, remaining, cancellationToken)
                ?? throw new HttpWireException("The message ended before the header section was complete.");
            remaining -= line.Length;
            if (HttpPipe.WithoutLineEnding(line).IsEmpty)
            {
                return new HttpWireHead(start, line, headers);
            }

            if (headers.Count == MaxHeaders)
            {
                throw new HttpWireException("The message has too many HTTP headers.");
            }

            headers.Add(HttpWireHeader.Parse(line));
        }
    }

    /// <summary>Returns a copy of this head with a rule's header edits applied in order.</summary>
    /// <param name="contentLength">The length of a body that replaces the original, which sets Content-Length.</param>
    /// <exception cref="HttpWireException">An edit is not allowed. All edits are checked before any is applied.</exception>
    public HttpWireHead WithEdits(IReadOnlyList<HeaderEdit> edits, long? contentLength = null)
    {
        var headers = new List<HttpWireHeader>(_headers);
        foreach (var edit in edits)
        {
            if (ProtectedFields.Contains(edit.Name))
            {
                throw new HttpWireException(
                    $"Rules cannot change the {edit.Name} field, which frames or routes the message.");
            }

            var index = headers.FindIndex(header => string.Equals(header.Name, edit.Name, StringComparison.OrdinalIgnoreCase));
            switch (edit.Kind)
            {
                case HeaderEditKind.Remove:
                    headers.RemoveAll(header => string.Equals(header.Name, edit.Name, StringComparison.OrdinalIgnoreCase));
                    break;
                case HeaderEditKind.Set:
                    var replacement = CreateField(edit);
                    headers.RemoveAll(header => string.Equals(header.Name, edit.Name, StringComparison.OrdinalIgnoreCase));
                    headers.Insert(index < 0 ? headers.Count : index, replacement);
                    break;
                case HeaderEditKind.Add:
                    headers.Add(CreateField(edit));
                    break;
                default:
                    throw new HttpWireException($"Unknown header edit {edit.Kind}.");
            }
        }

        if (contentLength is { } length)
        {
            if (IsChunked)
            {
                throw new HttpWireException("Rules can only replace bodies that have a Content-Length.");
            }

            var index = headers.FindIndex(header => string.Equals(header.Name, "Content-Length", StringComparison.OrdinalIgnoreCase));
            var field = HttpWireHeader.Parse(Encoding.ASCII.GetBytes(
                string.Create(CultureInfo.InvariantCulture, $"Content-Length: {length}\r\n")));
            if (index < 0)
            {
                headers.Add(field);
            }
            else
            {
                headers[index] = field;
            }
        }

        if (headers.Count > MaxHeaders)
        {
            throw new HttpWireException($"The edited message would have more than {MaxHeaders} header fields.");
        }

        if (_startLine.Length + _blankLine.Length + headers.Sum(header => header.Raw.Length) > MaxHeadBytes)
        {
            throw new HttpWireException($"The edited header section would exceed {MaxHeadBytes / 1024} KB.");
        }

        return new HttpWireHead(_startLine, _blankLine, headers);
    }

    /// <summary>The head of a response a rule made, with Overture's own Content-Length.</summary>
    /// <param name="closes">Whether to tell the client that the connection closes after this response.</param>
    /// <exception cref="HttpWireException">A field is not valid or is one Overture manages.</exception>
    public static HttpWireHead CreateResponse(
        int statusCode, IReadOnlyList<CapturedHeader> fields, long contentLength, bool closes)
    {
        var reason = Microsoft.AspNetCore.WebUtilities.ReasonPhrases.GetReasonPhrase(statusCode);
        var status = string.Create(CultureInfo.InvariantCulture, $"HTTP/1.1 {statusCode} {reason}").TrimEnd();
        var startLine = Encoding.ASCII.GetBytes(status + "\r\n");
        var headers = new List<HttpWireHeader>(fields.Count + 2);
        foreach (var field in fields)
        {
            if (ProtectedFields.Contains(field.Name))
            {
                throw new HttpWireException(
                    $"Rules cannot set the {field.Name} field in an answer; Overture manages it.");
            }

            headers.Add(CreateField(new HeaderEdit(HeaderEditKind.Add, field.Name, field.Value)));
        }

        headers.Add(HttpWireHeader.Parse(Encoding.ASCII.GetBytes(
            string.Create(CultureInfo.InvariantCulture, $"Content-Length: {contentLength}\r\n"))));
        if (closes)
        {
            headers.Add(HttpWireHeader.Parse("Connection: close\r\n"u8.ToArray()));
        }

        if (headers.Count > MaxHeaders)
        {
            throw new HttpWireException($"The answer would have more than {MaxHeaders} header fields.");
        }

        if (startLine.Length + 2 + headers.Sum(header => header.Raw.Length) > MaxHeadBytes)
        {
            throw new HttpWireException($"The answer's header section would exceed {MaxHeadBytes / 1024} KB.");
        }

        return new HttpWireHead(startLine, "\r\n"u8.ToArray(), headers);
    }

    public IEnumerable<string> Values(string name)
    {
        return _headers.Where(header => string.Equals(header.Name, name, StringComparison.OrdinalIgnoreCase))
            .Select(header => header.Value);
    }

    public IReadOnlyList<CapturedHeader> CaptureHeaders()
    {
        return _headers.Select(header => header.ToCapture()).ToArray();
    }

    public bool ClosesConnection(string version)
    {
        return _connectionOptions.Contains("close") || (version == "HTTP/1.0" && !_connectionOptions.Contains("keep-alive"));
    }

    public async Task WriteAsync(
        Stream output, byte[]? replacementStartLine, string? replacementHost, bool request,
        CancellationToken cancellationToken)
    {
        var head = new ArrayBufferWriter<byte>();
        var connectionOptions = _connectionOptions.Where(IsForwardedConnectionOption).ToArray();
        var rewriteConnection = connectionOptions.Length != _connectionOptions.Count;
        head.Write(replacementStartLine ?? _startLine);
        foreach (var header in _headers)
        {
            if (string.Equals(header.Name, "Proxy-Connection", StringComparison.OrdinalIgnoreCase) ||
                (request && string.Equals(header.Name, "Proxy-Authorization", StringComparison.OrdinalIgnoreCase)) ||
                (_connectionOptions.Contains(header.Name) && !string.Equals(header.Name, "Upgrade", StringComparison.OrdinalIgnoreCase)) ||
                (rewriteConnection && string.Equals(header.Name, "Connection", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (replacementHost is not null && string.Equals(header.Name, "Host", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            head.Write(header.Raw);
        }

        if (rewriteConnection && connectionOptions.Length > 0)
        {
            head.Write(Encoding.ASCII.GetBytes($"Connection: {string.Join(", ", connectionOptions)}\r\n"));
        }

        if (replacementHost is not null)
        {
            head.Write(Encoding.ASCII.GetBytes($"Host: {replacementHost}\r\n"));
        }

        head.Write(_blankLine);
        await output.WriteAsync(head.WrittenMemory, cancellationToken);
        await output.FlushAsync(cancellationToken);
    }

    private static HttpWireHeader CreateField(HeaderEdit edit)
    {
        if (!HttpWireHeader.IsToken(Encoding.UTF8.GetBytes(edit.Name)))
        {
            throw new HttpWireException($"\"{edit.Name}\" is not a valid header field name.");
        }

        if (edit.Value is null)
        {
            throw new HttpWireException($"The edit to {edit.Name} has no value.");
        }

        var value = Encoding.UTF8.GetBytes(edit.Value);
        if (HttpWireHeader.HasInvalidValueBytes(value))
        {
            throw new HttpWireException($"The new value of {edit.Name} contains line breaks or other control characters.");
        }

        return HttpWireHeader.Parse([.. Encoding.ASCII.GetBytes(edit.Name + ": "), .. value, .. "\r\n"u8]);
    }

    private static bool IsForwardedConnectionOption(string value)
    {
        return string.Equals(value, "close", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "keep-alive", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "upgrade", StringComparison.OrdinalIgnoreCase);
    }
}
