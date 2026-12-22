using System.IO.Compression;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Overture.Tests.Support;

/// <summary>A local origin server with plain HTTP and HTTPS endpoints, so tests never depend on external sites.</summary>
internal sealed class LoopbackOrigin : IAsyncDisposable
{
    public const string SampleBody = "Overture loopback test\n";
    public const string SampleQuery = "?source=test%2Fclient";
    public const int LargeBodySize = 200 * 1024;

    /// <summary>The size of /huge, which is too large to pass between the proxy and the rules worker inline.</summary>
    public const int HugeBodySize = 3 * 1024 * 1024;

    public const byte HugeBodyByte = (byte)'y';
    public const string StreamedChunk = "first chunk\n";
    public const string EchoedHeader = "X-Name";
    public const string EchoedResponseHeader = "X-Name-Echo";
    public const string FixedBody = "fixed length body";

    /// <summary>How long /late waits before it responds.</summary>
    public static readonly TimeSpan LateDelay = TimeSpan.FromSeconds(2.5);

    private readonly WebApplication _app;

    private LoopbackOrigin(WebApplication app, X509Certificate2 certificate)
    {
        _app = app;
        Certificate = certificate;
        var urls = app.Urls.Select(url => new Uri(url)).ToArray();
        HttpBase = urls.Single(url => url.Scheme == Uri.UriSchemeHttp);
        HttpsBase = urls.Single(url => url.Scheme == Uri.UriSchemeHttps);
    }

    public X509Certificate2 Certificate { get; }

    public Uri HttpBase { get; }

    public Uri HttpsBase { get; }

    /// <param name="certificate">The HTTPS certificate, which the origin disposes; by default one the test root signs.</param>
    public static async Task<LoopbackOrigin> StartAsync(
        CancellationToken cancellationToken, X509Certificate2? certificate = null)
    {
        certificate ??= TestCertificate.Create();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            // Lets /header send non-ASCII response header values.
            options.ResponseHeaderEncodingSelector = _ => Encoding.UTF8;
            options.Listen(IPAddress.Loopback, 0);
            options.Listen(IPAddress.Loopback, 0, endpoint => endpoint.UseHttps(certificate));
        });

        var app = builder.Build();
        app.UseWebSockets();
        app.Run(HandleAsync);
        await app.StartAsync(cancellationToken);
        return new LoopbackOrigin(app, certificate);
    }

    public Uri Http(string pathAndQuery)
    {
        return new Uri(HttpBase, pathAndQuery);
    }

    public Uri Https(string pathAndQuery)
    {
        return new Uri(HttpsBase, pathAndQuery);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        Certificate.Dispose();
    }

    private static async Task HandleAsync(HttpContext context)
    {
        var request = context.Request;
        var response = context.Response;
        switch (request.Path.Value)
        {
            case "/ws" when context.WebSockets.IsWebSocketRequest:
                await EchoWebSocketAsync(context);
                return;

            case "/sample":
                if (request.QueryString.Value != SampleQuery ||
                    request.Headers["X-Request"] != "capture-test" ||
                    request.Headers.ContainsKey("X-Hop"))
                {
                    response.StatusCode = StatusCodes.Status400BadRequest;
                    return;
                }

                response.StatusCode = StatusCodes.Status201Created;
                response.Headers["X-Origin"] = "loopback";
                await response.WriteAsync(SampleBody, context.RequestAborted);
                return;

            case "/echo":
                using (var reader = new StreamReader(request.Body, Encoding.UTF8))
                {
                    var body = await reader.ReadToEndAsync(context.RequestAborted);
                    await response.WriteAsJsonAsync(new
                    {
                        method = request.Method,
                        received = body
                    }, context.RequestAborted);
                }

                return;

            case "/echo-xml":
                response.ContentType = "application/xml";
                await request.Body.CopyToAsync(response.Body, context.RequestAborted);
                return;

            case "/header":
                var value = request.Headers[EchoedHeader].ToString();
                response.Headers[EchoedResponseHeader] = value;
                response.ContentType = "text/plain; charset=utf-8";
                await response.WriteAsync(value, context.RequestAborted);
                return;

            case "/fixed":
                // Unlike WriteAsync alone, which Kestrel sends chunked, this has a Content-Length.
                response.ContentType = "text/plain; charset=utf-8";
                response.ContentLength = Encoding.UTF8.GetByteCount(FixedBody);
                await response.WriteAsync(FixedBody, context.RequestAborted);
                return;

            case "/json":
                await response.WriteAsJsonAsync(new
                {
                    message = "hello",
                    items = new[] { 1, 2, 3 }
                }, context.RequestAborted);
                return;

            case "/gzip":
                response.ContentType = "application/json";
                response.Headers.ContentEncoding = "gzip";
                await using (var gzip = new GZipStream(response.Body, CompressionLevel.Fastest, leaveOpen: true))
                {
                    await gzip.WriteAsync("{\"compressed\":true}"u8.ToArray(), context.RequestAborted);
                }

                return;

            case "/stream":
                // One chunk now, then nothing until the client goes away: only a proxy that streams delivers it.
                response.ContentType = "text/plain";
                await response.WriteAsync(StreamedChunk, context.RequestAborted);
                await response.Body.FlushAsync(context.RequestAborted);
                await Task.Delay(Timeout.Infinite, context.RequestAborted);
                return;

            case "/never":
                await Task.Delay(Timeout.Infinite, context.RequestAborted);
                return;

            case "/late":
                // Not tied to the client, since the point is to answer after it has left.
                await Task.Delay(LateDelay, CancellationToken.None);
                response.ContentType = "text/plain";
                response.ContentLength = LargeBodySize;
                await response.Body.WriteAsync(new byte[LargeBodySize], CancellationToken.None);
                return;

            case "/drop":
                context.Abort();
                return;

            case "/digest":
                // The length and SHA-256 of the request body, to check large bodies without echoing them.
                using (var received = new MemoryStream())
                {
                    await request.Body.CopyToAsync(received, context.RequestAborted);
                    response.ContentType = "text/plain";
                    await response.WriteAsync(
                        $"{received.Length} {Convert.ToHexString(SHA256.HashData(received.ToArray()))}", context.RequestAborted);
                }

                return;

            case "/huge":
                response.ContentType = "application/octet-stream";
                response.ContentLength = HugeBodySize;
                await response.Body.WriteAsync(Enumerable.Repeat(HugeBodyByte, HugeBodySize).ToArray(), context.RequestAborted);
                return;

            case "/large":
                response.ContentType = "text/plain";
                response.ContentLength = LargeBodySize;
                await response.Body.WriteAsync(Enumerable.Repeat((byte)'x', LargeBodySize).ToArray(), context.RequestAborted);
                return;

            default:
                await response.WriteAsync("ok", context.RequestAborted);
                return;
        }
    }

    /// <summary>Echoes text messages back until the client closes.</summary>
    private static async Task EchoWebSocketAsync(HttpContext context)
    {
        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        var buffer = new byte[4096];
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, context.RequestAborted);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, context.RequestAborted);
                return;
            }

            await socket.SendAsync(buffer.AsMemory(0, result.Count), result.MessageType, result.EndOfMessage, context.RequestAborted);
        }
    }
}
