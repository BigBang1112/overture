using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Overture.Contracts.Captures;
using Overture.Proxy.Capture;
using Overture.Proxy.Http;
using Overture.Proxy.Throttling;

namespace Overture.Proxy.Transport;

internal static class ByteRelay
{
    public static async Task RunAsync(
        HttpConnection client, HttpConnection upstream, ExchangeCapture? capture, NetworkThrottle? throttle,
        bool allowHalfClose, CancellationToken cancellationToken)
    {
        await using var toServer = new ThrottledStream(upstream.Stream, throttle?.Upload);
        await using var toClient = new ThrottledStream(client.Stream, throttle?.Download);
        var sent = new StrongBox<long>();
        var received = new StrongBox<long>();
        using var relay = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var upload = HttpPipe.CopyAsync(client.Input, toServer, null, null, sent, relay.Token);
        var download = HttpPipe.CopyAsync(upstream.Input, toClient, null, null, received, relay.Token);

        try
        {
            var first = await Task.WhenAny(upload, download);
            if (allowHalfClose && first == upload && upload.IsCompletedSuccessfully)
            {
                try
                {
                    upstream.Socket.Shutdown(SocketShutdown.Send);
                    await download;
                }
                catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException)
                {
                    // The peer might close while the remaining bytes drain.
                }
            }
        }
        finally
        {
            await relay.CancelAsync();
            await Task.WhenAll(upload, download).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (capture is not null)
            {
                capture.BytesSent = sent.Value;
                capture.BytesReceived = received.Value;
                capture.MarkDownloaded();
                capture.Publish(CaptureState.Completed);
            }
        }
    }
}
