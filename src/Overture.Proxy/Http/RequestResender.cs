using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Overture.Contracts.Captures;
using Overture.Contracts.Ipc.Commands;
using Overture.Proxy.Capture;
using Overture.Proxy.Transport;
using Overture.Proxy.Tunnels;

namespace Overture.Proxy.Http;

/// <summary>
/// Sends requests the desktop asks for. Each one goes to the forwarder over its own loopback connection, as a
/// client's request would, so rules and capture treat it like any other.
/// </summary>
internal sealed class RequestResender(HttpForwarder forwarder, CaptureOutbox outbox, string captureFolder, ILogger logger)
{
    /// <summary>Shown as the client of resent requests.</summary>
    public static readonly CapturedClientProcess Sender = new(Environment.ProcessId, "Overture");

    private readonly Lock _gate = new();
    private readonly List<Task> _running = [];

    public void Start(ResendRequest command, CancellationToken cancellationToken)
    {
        var sending = SendAsync(command, cancellationToken);
        lock (_gate)
        {
            _running.RemoveAll(task => task.IsCompleted);
            _running.Add(sending);
        }
    }

    /// <summary>Waits for requests still being sent, which stop when the token given to <see cref="Start"/> does.</summary>
    public Task WhenStoppedAsync()
    {
        lock (_gate)
        {
            return Task.WhenAll(_running);
        }
    }

    /// <summary>
    /// Writes a request's start line and headers as a proxy client sends them: absolute-form for http, origin-form
    /// for https, which the forwarder receives as if through an inspected tunnel.
    /// </summary>
    /// <param name="bodyLength">The length of the body that follows the head.</param>
    /// <returns>Why the request can't be sent, or null when <paramref name="head"/> and <paramref name="address"/> hold it.</returns>
    internal static string? TryWriteHead(ResendRequest command, long bodyLength, out Uri address, out byte[] head)
    {
        address = null!;
        head = [];
        if (!command.Method.All(char.IsAscii) || !HttpWireHeader.IsToken(Encoding.ASCII.GetBytes(command.Method)))
        {
            return "The method must be a single word, such as GET or POST.";
        }

        if (command.Method == "CONNECT")
        {
            return "Overture can't resend a CONNECT request.";
        }

        if (!Uri.TryCreate(command.Url, UriKind.Absolute, out var url) ||
            (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps) || url.IdnHost.Length == 0)
        {
            return "The URL must be an absolute http or https URL.";
        }

        if (url.UserInfo.Length != 0)
        {
            return "The URL can't include a user name or password. Send credentials in a header instead.";
        }

        var authority = new UriBuilder(url.Scheme, url.IdnHost, url.Port).Uri.Authority;
        var text = new StringBuilder();
        text.Append(command.Method).Append(' ')
            .Append(url.Scheme == Uri.UriSchemeHttp ? $"http://{authority}{url.PathAndQuery}" : url.PathAndQuery)
            .Append(" HTTP/1.1\r\n");
        text.Append("Host: ").Append(authority).Append("\r\n");
        foreach (var header in command.Headers)
        {
            if (!header.Name.All(char.IsAscii) || !HttpWireHeader.IsToken(Encoding.ASCII.GetBytes(header.Name)))
            {
                return $"\"{Shorten(header.Name)}\" isn't a valid header name.";
            }

            if (header.Value.Any(character => character is < ' ' and not '\t' or '\x7f'))
            {
                return $"The {Shorten(header.Name)} header's value contains a line break or control character.";
            }

            if (!ResendRequest.IsManaged(header.Name))
            {
                text.Append(header.Name).Append(": ").Append(header.Value.Trim(' ', '\t')).Append("\r\n");
            }
        }

        if (bodyLength > 0 || command.Method is "POST" or "PUT" or "PATCH")
        {
            text.Append("Content-Length: ").Append(bodyLength.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        }

        // One request per connection: the forwarder finishes after the response, which ends the connection.
        text.Append("Connection: close\r\n\r\n");
        head = Encoding.UTF8.GetBytes(text.ToString());
        if (head.Length > HttpWireHead.MaxHeadBytes)
        {
            head = [];
            return $"The request line and headers exceed the {HttpWireHead.MaxHeadBytes / 1024} KB that Overture accepts.";
        }

        address = url;
        return null;
    }

    private static string Shorten(string text)
    {
        return text.Length > 40 ? text[..39] + "…" : text;
    }

    private async Task SendAsync(ResendRequest command, CancellationToken cancellationToken)
    {
        // Leave the desktop a moment to return before the work starts.
        await Task.Yield();
        var bodyFile = OwnedBodyFile(command.BodyFile);
        try
        {
            if (command.BodyFile is not null && bodyFile is null)
            {
                Fail(command, "Overture could not read the body to send.");
                return;
            }

            await using var body = bodyFile is null ? null : OpenBody(bodyFile);
            if (bodyFile is not null && body is null)
            {
                Fail(command, "Overture could not read the body to send.");
                return;
            }

            var failure = TryWriteHead(command, body?.Length ?? 0, out var address, out var head);
            if (failure is not null)
            {
                Fail(command, failure);
                return;
            }

            await ForwardAsync(command, address, head, body, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException)
        {
            // The forwarder records what went wrong with the exchange itself; this is only the loopback connection.
        }
        catch (Exception exception)
        {
            ProxyLog.ForwardingFailed(logger, exception.GetType().FullName);
        }
        finally
        {
            if (bodyFile is not null)
            {
                TryDelete(bodyFile);
            }
        }
    }

    /// <summary>Connects a loopback client to a connection the forwarder serves, and sends the request over it.</summary>
    private async Task ForwardAsync(
        ResendRequest command, Uri address, byte[] head, FileStream? body, CancellationToken cancellationToken)
    {
        using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        listener.Listen(1);
        using var client = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        var accepting = listener.AcceptAsync(cancellationToken).AsTask();
        await client.ConnectAsync(listener.LocalEndPoint!, cancellationToken);
        using var served = await accepting;
        listener.Close();
        if (!Equals(served.RemoteEndPoint, client.LocalEndPoint))
        {
            // Another program connected to the port first.
            Fail(command, "Another program interfered with the connection Overture uses to send the request.");
            return;
        }

        served.NoDelay = true;
        using var tunnel = address.Scheme == Uri.UriSchemeHttps
            ? new InspectedTunnel(address.IdnHost, address.Port, clientTls: null, initialSocket: null, TimeSpan.Zero)
            : null;
        await using var output = new NetworkStream(client, ownsSocket: false);
        var sending = WriteAsync(output, head, body, cancellationToken);
        // Reading everything back keeps the forwarder from waiting on a full socket buffer.
        var reading = output.CopyToAsync(Stream.Null, cancellationToken);
        try
        {
            await using var stream = new NetworkStream(served, ownsSocket: false);
            await using var connection = new HttpConnection(served, stream, Sender) { ResendId = command.ResendId };
            await forwarder.ServeAsync(connection, tunnel, cancellationToken);
        }
        finally
        {
            // Closing the served side ends both the read and any write the forwarder stopped taking.
            served.Close();
            await Task.WhenAll(sending, reading).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private static async Task WriteAsync(Stream output, byte[] head, FileStream? body, CancellationToken cancellationToken)
    {
        await output.WriteAsync(head, cancellationToken);
        if (body is not null)
        {
            await body.CopyToAsync(output, cancellationToken);
        }
    }

    private void Fail(ResendRequest command, string failure)
    {
        var capture = new ExchangeCapture(outbox, CaptureKind.Http, command.Method, command.Url, Sender)
        {
            ResendId = command.ResendId
        };
        HttpErrorResponse.Fail(capture, failure);
    }

    /// <summary>The body file, if it is in the folder the desktop writes them to; the proxy deletes only those.</summary>
    private string? OwnedBodyFile(string? file)
    {
        if (file is null)
        {
            return null;
        }

        try
        {
            var folder = Path.GetFullPath(Path.Combine(captureFolder, ResendRequest.BodyFolder)) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(file);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return full.StartsWith(folder, comparison) ? full : null;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static FileStream? OpenBody(string file)
    {
        try
        {
            return new FileStream(
                file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
