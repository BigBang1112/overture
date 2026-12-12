using System.Buffers;
using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using Overture.Contracts.Captures;

namespace Overture.Proxy.Http;

internal sealed class HttpWireHead
{
    private const int MaxHeadBytes = 64 * 1024;
    private const int MaxStartLine = 16 * 1024;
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

            if (headers.Count == 256)
            {
                throw new HttpWireException("The message has too many HTTP headers.");
            }

            headers.Add(HttpWireHeader.Parse(line));
        }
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

    private static bool IsForwardedConnectionOption(string value)
    {
        return string.Equals(value, "close", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "keep-alive", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "upgrade", StringComparison.OrdinalIgnoreCase);
    }
}
