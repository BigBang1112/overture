using System.Buffers;
using System.Globalization;
using System.Text;

namespace Overture.Proxy;

/// <summary>
/// Lowercases the scheme of absolute-form request targets, such as <c>HTTP://host/</c>, which some old libcurl
/// builds send to proxies. Schemes are case-insensitive (RFC 3986 section 3.1), but Kestrel recognizes only
/// lowercase <c>http://</c> and <c>https://</c> and rejects anything else with 400.
/// </summary>
/// <remarks>
/// It follows HTTP/1.1 message framing so that only request lines change and bodies pass through untouched. The
/// rewrite keeps every byte in place, so lengths never change. When the framing can't be followed, such as after a
/// protocol upgrade or an unparsable header, it stops changing anything.
/// </remarks>
internal sealed class SchemeCaseNormalizer
{
    public const string ItemKey = "Overture.SchemeCaseNormalized";
    private const int MaxHeadSize = 64 * 1024;
    private const int MaxLineSize = 1024;
    private const int MaxPeekSize = 64;
    private static ReadOnlySpan<byte> HeadTerminator => "\r\n\r\n"u8;

    private readonly List<byte> _buffer = [];
    private bool _methodStarted;
    private long _remaining;

    public RequestFramingState State { get; private set; } = RequestFramingState.Method;

    /// <summary>
    /// Decides from a connection's first bytes whether its request line has an http or https scheme that is not
    /// lowercase. Returns null when more bytes are needed to decide.
    /// </summary>
    public static bool? HasNonLowercaseScheme(in ReadOnlySequence<byte> start)
    {
        Span<byte> bytes = stackalloc byte[MaxPeekSize];
        var length = (int)Math.Min(start.Length, MaxPeekSize);
        start.Slice(0, length).CopyTo(bytes);
        bytes = bytes[..length];

        var space = bytes.IndexOf((byte)' ');
        if (space < 0)
        {
            return length == MaxPeekSize ? false : null;
        }

        var target = bytes[(space + 1)..];
        var letters = 0;
        while (letters < target.Length && char.IsAsciiLetter((char)target[letters]))
        {
            letters++;
        }

        if (letters == target.Length)
        {
            return length == MaxPeekSize ? false : null;
        }

        var scheme = target[..letters];
        var isHttp = Ascii.EqualsIgnoreCase(scheme, "http"u8) || Ascii.EqualsIgnoreCase(scheme, "https"u8);
        return isHttp && target[letters] == (byte)':' && scheme.ContainsAnyInRange((byte)'A', (byte)'Z');
    }

    /// <summary>Rewrites the next bytes the client sent, in place.</summary>
    public void Process(Span<byte> data)
    {
        for (var index = 0; index < data.Length; index++)
        {
            switch (State)
            {
                case RequestFramingState.Method:
                    // Servers ignore empty lines before a request line (RFC 9112 section 2.2).
                    if (!_methodStarted && data[index] is (byte)'\r' or (byte)'\n')
                    {
                        continue;
                    }

                    _methodStarted = true;
                    Append(data[index]);
                    if (data[index] == (byte)' ')
                    {
                        // CONNECT targets are host:port, so their first letters are a host name, not a scheme.
                        State = IsConnect() ? RequestFramingState.Head : RequestFramingState.Scheme;
                    }
                    else if (_buffer.Count > MaxLineSize)
                    {
                        State = RequestFramingState.PassThrough;
                    }

                    break;

                case RequestFramingState.Scheme:
                    if (char.IsAsciiLetter((char)data[index]))
                    {
                        data[index] = (byte)char.ToLowerInvariant((char)data[index]);
                    }
                    else
                    {
                        State = RequestFramingState.Head;
                    }

                    Append(data[index]);
                    break;

                case RequestFramingState.Head:
                    Append(data[index]);
                    if (EndsWith(HeadTerminator))
                    {
                        CompleteHead();
                    }
                    else if (_buffer.Count > MaxHeadSize)
                    {
                        State = RequestFramingState.PassThrough;
                    }

                    break;

                case RequestFramingState.Body:
                case RequestFramingState.ChunkData:
                case RequestFramingState.ChunkDataEnd:
                    var skipped = (int)Math.Min(_remaining, data.Length - index);
                    index += skipped - 1;
                    _remaining -= skipped;
                    if (_remaining == 0)
                    {
                        CompleteSkip();
                    }

                    break;

                case RequestFramingState.ChunkSize:
                    Append(data[index]);
                    if (data[index] == (byte)'\n')
                    {
                        CompleteChunkSize();
                    }
                    else if (_buffer.Count > MaxLineSize)
                    {
                        State = RequestFramingState.PassThrough;
                    }

                    break;

                case RequestFramingState.Trailers:
                    Append(data[index]);
                    if (data[index] == (byte)'\n')
                    {
                        CompleteTrailerLine();
                    }
                    else if (_buffer.Count > MaxLineSize)
                    {
                        State = RequestFramingState.PassThrough;
                    }

                    break;

                default:
                    return;
            }
        }
    }

    private void Append(byte value)
    {
        _buffer.Add(value);
    }

    private bool IsConnect()
    {
        var connect = "CONNECT "u8;
        if (_buffer.Count != connect.Length)
        {
            return false;
        }

        for (var index = 0; index < connect.Length; index++)
        {
            if (char.ToUpperInvariant((char)_buffer[index]) != connect[index])
            {
                return false;
            }
        }

        return true;
    }

    private bool EndsWith(ReadOnlySpan<byte> suffix)
    {
        if (_buffer.Count < suffix.Length)
        {
            return false;
        }

        for (var index = 0; index < suffix.Length; index++)
        {
            if (_buffer[_buffer.Count - suffix.Length + index] != suffix[index])
            {
                return false;
            }
        }

        return true;
    }

    private void StartRequest()
    {
        _buffer.Clear();
        _methodStarted = false;
        State = RequestFramingState.Method;
    }

    /// <summary>Works out how the request's body is framed (RFC 9112 section 6.3).</summary>
    private void CompleteHead()
    {
        var lines = Encoding.Latin1.GetString(_buffer.ToArray()).Split("\r\n");
        _buffer.Clear();
        var method = lines[0].Split(' ')[0];
        string? transferEncoding = null;
        string? contentLength = null;
        var upgrade = false;
        foreach (var line in lines.AsSpan(1))
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                continue;
            }

            var name = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            if (name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
            {
                transferEncoding = transferEncoding is null ? value : $"{transferEncoding}, {value}";
            }
            else if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                contentLength = value;
            }
            else if (name.Equals("Upgrade", StringComparison.OrdinalIgnoreCase))
            {
                upgrade = true;
            }
        }

        // After CONNECT or an upgrade the connection may stop carrying HTTP requests.
        if (upgrade || method.Equals("CONNECT", StringComparison.OrdinalIgnoreCase))
        {
            State = RequestFramingState.PassThrough;
            return;
        }

        if (transferEncoding is not null)
        {
            var codings = transferEncoding.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            State = codings.Length > 0 && codings[^1].Equals("chunked", StringComparison.OrdinalIgnoreCase)
                ? RequestFramingState.ChunkSize
                : RequestFramingState.PassThrough;
            return;
        }

        if (contentLength is null)
        {
            StartRequest();
            return;
        }

        if (!long.TryParse(contentLength, NumberStyles.None, CultureInfo.InvariantCulture, out var length))
        {
            State = RequestFramingState.PassThrough;
            return;
        }

        if (length == 0)
        {
            StartRequest();
            return;
        }

        _remaining = length;
        State = RequestFramingState.Body;
    }

    private void CompleteChunkSize()
    {
        var line = Encoding.Latin1.GetString(_buffer.ToArray()).TrimEnd('\r', '\n');
        _buffer.Clear();
        var extension = line.IndexOf(';', StringComparison.Ordinal);
        var size = (extension < 0 ? line : line[..extension]).Trim();
        if (!long.TryParse(size, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var length) || length < 0)
        {
            State = RequestFramingState.PassThrough;
            return;
        }

        if (length == 0)
        {
            State = RequestFramingState.Trailers;
            return;
        }

        _remaining = length;
        State = RequestFramingState.ChunkData;
    }

    private void CompleteTrailerLine()
    {
        var empty = _buffer.Count == 1 || (_buffer.Count == 2 && _buffer[0] == (byte)'\r');
        _buffer.Clear();
        if (empty)
        {
            StartRequest();
        }
    }

    private void CompleteSkip()
    {
        switch (State)
        {
            case RequestFramingState.ChunkData:
                // Each chunk's data ends with CRLF.
                _remaining = 2;
                State = RequestFramingState.ChunkDataEnd;
                break;
            case RequestFramingState.ChunkDataEnd:
                State = RequestFramingState.ChunkSize;
                break;
            default:
                StartRequest();
                break;
        }
    }
}
