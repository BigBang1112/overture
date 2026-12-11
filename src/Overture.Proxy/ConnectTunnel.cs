using System.Buffers;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.AspNetCore.Connections;
using Overture.Contracts;

namespace Overture.Proxy;

/// <summary>
/// Kestrel connection middleware that relays CONNECT tunnels byte for byte. Kestrel's HTTP layer treats a CONNECT
/// body as an ordinary message body, so tunnels are taken over before it sees the connection; every other
/// connection passes through untouched.
/// </summary>
internal sealed class ConnectTunnel(CaptureOutbox outbox, ILogger<ConnectTunnel> logger)
{
    public const string NotInspectedReason =
        "HTTPS inspection is off, so Overture relayed this connection without decrypting it. " +
        "The requests inside the tunnel are not visible.";

    private const int MaxRequestHeadSize = 16 * 1024;
    private const int RelayBufferSize = 16 * 1024;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
    private static ReadOnlySpan<byte> ConnectPrefix => "CONNECT "u8;
    private static ReadOnlySpan<byte> HeadTerminator => "\r\n\r\n"u8;

    public ConnectionDelegate Wrap(ConnectionDelegate next)
    {
        return connection => HandleAsync(connection, next);
    }

    private static bool? MatchesConnect(in ReadOnlySequence<byte> buffer)
    {
        Span<byte> start = stackalloc byte[ConnectPrefix.Length];
        var length = (int)Math.Min(buffer.Length, start.Length);
        buffer.Slice(0, length).CopyTo(start);

        if (!ConnectPrefix.StartsWith(start[..length]))
        {
            return false;
        }

        return length == ConnectPrefix.Length ? true : null;
    }

    private static bool TryParseHead(
        in ReadOnlySequence<byte> buffer,
        out SequencePosition end,
        out string requestLine,
        out List<CapturedHeader> headers)
    {
        var reader = new SequenceReader<byte>(buffer);
        requestLine = string.Empty;
        headers = [];
        if (!reader.TryReadTo(out ReadOnlySequence<byte> head, HeadTerminator))
        {
            end = default;
            return false;
        }

        end = reader.Position;
        var lines = Encoding.Latin1.GetString(head).Split("\r\n");
        requestLine = lines[0];
        foreach (var line in lines.AsSpan(1))
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                headers.Add(new CapturedHeader(line[..colon].Trim(), line[(colon + 1)..].Trim()));
            }
        }

        return true;
    }

    private static bool TryParseAuthority(string requestLine, out string authority, out string host, out int port)
    {
        authority = string.Empty;
        host = string.Empty;
        port = 0;

        var parts = requestLine.Split(' ');
        if (parts is not ["CONNECT", var target, var version] || !version.StartsWith("HTTP/1.", StringComparison.Ordinal))
        {
            return false;
        }

        authority = target;
        if (!Uri.TryCreate("tcp://" + target, UriKind.Absolute, out var uri) ||
            uri.IsDefaultPort || uri.Port is <= 0 or > 65535 ||
            uri.PathAndQuery != "/" || uri.UserInfo.Length != 0 ||
            uri.HostNameType is UriHostNameType.Unknown or UriHostNameType.Basic)
        {
            return false;
        }

        host = uri.IdnHost;
        port = uri.Port;
        return true;
    }

    private static async Task WriteResponseAsync(PipeWriter output, string head, CancellationToken cancellationToken)
    {
        await output.WriteAsync(Encoding.ASCII.GetBytes(head), cancellationToken);
    }

    private static async Task UploadAsync(
        PipeReader input, Socket socket, StrongBox<long> sent, CancellationToken cancellationToken)
    {
        while (true)
        {
            var result = await input.ReadAsync(cancellationToken);
            var buffer = result.Buffer;
            foreach (var segment in buffer)
            {
                var remaining = segment;
                while (!remaining.IsEmpty)
                {
                    var written = await socket.SendAsync(remaining, SocketFlags.None, cancellationToken);
                    remaining = remaining[written..];
                    sent.Value += written;
                }
            }

            input.AdvanceTo(buffer.End);
            if (result.IsCompleted || result.IsCanceled)
            {
                break;
            }
        }

        try
        {
            // The client finished sending; let the server see end of stream while its reply drains.
            socket.Shutdown(SocketShutdown.Send);
        }
        catch (SocketException)
        {
            // The server already closed the connection.
        }
    }

    private static async Task DownloadAsync(
        Socket socket, PipeWriter output, StrongBox<long> received, CancellationToken cancellationToken)
    {
        while (true)
        {
            var memory = output.GetMemory(RelayBufferSize);
            var read = await socket.ReceiveAsync(memory, SocketFlags.None, cancellationToken);
            if (read == 0)
            {
                break;
            }

            output.Advance(read);
            received.Value += read;
            var flush = await output.FlushAsync(cancellationToken);
            if (flush.IsCompleted || flush.IsCanceled)
            {
                break;
            }
        }
    }

    private async Task HandleAsync(ConnectionContext connection, ConnectionDelegate next)
    {
        bool isConnect;
        try
        {
            isConnect = await PeekConnectAsync(connection.Transport.Input, connection.ConnectionClosed);
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException or ConnectionResetException)
        {
            return;
        }

        if (isConnect)
        {
            await TunnelAsync(connection);
        }
        else
        {
            await next(connection);
        }
    }

    /// <summary>Reads until the first bytes decide whether this is a CONNECT, then leaves them unconsumed.</summary>
    private static async Task<bool> PeekConnectAsync(PipeReader input, CancellationToken cancellationToken)
    {
        while (true)
        {
            var result = await input.ReadAsync(cancellationToken);
            var buffer = result.Buffer;
            var matches = MatchesConnect(buffer);
            if (matches is not null || result.IsCompleted)
            {
                // Rewind so the HTTP layer reads the request from the start.
                input.AdvanceTo(buffer.Start);
                return matches == true;
            }

            input.AdvanceTo(buffer.Start, buffer.End);
        }
    }

    private async Task TunnelAsync(ConnectionContext connection)
    {
        var input = connection.Transport.Input;
        var output = connection.Transport.Output;
        var closed = connection.ConnectionClosed;

        string requestLine;
        List<CapturedHeader> headers;
        try
        {
            (requestLine, headers) = await ReadHeadAsync(input, closed) ?? (string.Empty, new List<CapturedHeader>());
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException or ConnectionResetException)
        {
            return;
        }

        var validRequest = TryParseAuthority(requestLine, out var authority, out var host, out var port);
        var capture = outbox.IsRecording
            ? new ExchangeCapture(outbox, CaptureKind.Tunnel, "CONNECT", authority.Length == 0 ? requestLine : authority)
            {
                RequestHeaders = headers
            }
            : null;

        try
        {
            if (!validRequest)
            {
                await RejectAsync(output, capture, 400, "Bad Request", "The CONNECT request was malformed.", closed);
                return;
            }

            capture?.Publish(CaptureState.InProgress);
            using var socket = await ConnectAsync(host, port, capture, output, closed);
            if (socket is null)
            {
                return;
            }

            await WriteResponseAsync(output, "HTTP/1.1 200 Connection Established\r\n\r\n", closed);
            if (capture is not null)
            {
                capture.StatusCode = 200;
                capture.TunnelReason = NotInspectedReason;
                capture.Publish(CaptureState.InProgress);
            }

            await RelayAsync(input, output, socket, capture, closed);
        }
        catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException or ConnectionResetException)
        {
            // An open tunnel ending abruptly is normal and RelayAsync already recorded it.
            if (capture is not null && capture.StatusCode != 200)
            {
                capture.Failure ??= "The client closed the connection before the tunnel opened.";
                capture.Publish(CaptureState.Failed);
            }
        }
        catch (Exception exception)
        {
            ProxyLog.TunnelFailed(logger, exception.GetType().FullName);
            if (capture is not null)
            {
                capture.Failure = "The proxy failed while relaying the tunnel.";
                capture.Publish(CaptureState.Failed);
            }
        }
    }

    private static async Task<(string RequestLine, List<CapturedHeader> Headers)?> ReadHeadAsync(
        PipeReader input, CancellationToken cancellationToken)
    {
        while (true)
        {
            var result = await input.ReadAsync(cancellationToken);
            var buffer = result.Buffer;
            if (TryParseHead(buffer, out var end, out var requestLine, out var headers))
            {
                input.AdvanceTo(end);
                return (requestLine, headers);
            }

            if (result.IsCompleted || buffer.Length > MaxRequestHeadSize)
            {
                input.AdvanceTo(buffer.End);
                return null;
            }

            input.AdvanceTo(buffer.Start, buffer.End);
        }
    }

    private static async Task RejectAsync(
        PipeWriter output,
        ExchangeCapture? capture,
        int statusCode,
        string reason,
        string failure,
        CancellationToken cancellationToken)
    {
        if (capture is not null)
        {
            capture.StatusCode = statusCode;
            capture.Failure = failure;
            capture.Publish(CaptureState.Failed);
        }

        var body = Encoding.UTF8.GetBytes(failure + "\n");
        await WriteResponseAsync(
            output,
            $"HTTP/1.1 {statusCode} {reason}\r\nContent-Type: text/plain; charset=utf-8\r\n" +
            $"Content-Length: {body.Length}\r\nConnection: close\r\n\r\n",
            cancellationToken);
        await output.WriteAsync(body, cancellationToken);
    }

    private static async Task<Socket?> ConnectAsync(
        string host, int port, ExchangeCapture? capture, PipeWriter output, CancellationToken closed)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true
        };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(closed);
        timeout.CancelAfter(ConnectTimeout);
        var started = Stopwatch.GetTimestamp();
        string failure;
        try
        {
            await socket.ConnectAsync(new DnsEndPoint(host, port), timeout.Token);
            if (capture is not null)
            {
                capture.ConnectTime = Stopwatch.GetElapsedTime(started);
            }

            return socket;
        }
        catch (SocketException exception)
        {
            failure = FailureDescriptions.DescribeConnection(exception.SocketErrorCode);
        }
        catch (OperationCanceledException) when (!closed.IsCancellationRequested)
        {
            failure = FailureDescriptions.DescribeConnection(SocketError.TimedOut);
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        socket.Dispose();
        await RejectAsync(output, capture, 502, "Bad Gateway", failure, closed);
        return null;
    }

    private static async Task RelayAsync(
        PipeReader input, PipeWriter output, Socket socket, ExchangeCapture? capture, CancellationToken closed)
    {
        var sent = new StrongBox<long>();
        var received = new StrongBox<long>();
        using var relay = CancellationTokenSource.CreateLinkedTokenSource(closed);
        var upload = UploadAsync(input, socket, sent, relay.Token);
        var download = DownloadAsync(socket, output, received, relay.Token);
        try
        {
            var first = await Task.WhenAny(upload, download);
            if (!first.IsCompletedSuccessfully)
            {
                await relay.CancelAsync();
            }
            else if (first == download)
            {
                // The server closed its side; nothing the client still sends can be delivered.
                input.CancelPendingRead();
            }

            // After a client half-close, keep relaying the server's reply until it closes too.
            await Task.WhenAll(upload, download);
        }
        finally
        {
            if (capture is not null)
            {
                capture.BytesSent = sent.Value;
                capture.BytesReceived = received.Value;
                capture.Publish(CaptureState.Completed);
            }
        }
    }
}
