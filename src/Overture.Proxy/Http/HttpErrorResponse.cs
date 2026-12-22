using System.Globalization;
using System.Text;
using Overture.Contracts.Captures;
using Overture.Proxy.Capture;

namespace Overture.Proxy.Http;

internal static class HttpErrorResponse
{
    public static void Fail(ExchangeCapture? capture, string failure, FailureKind? kind = null)
    {
        if (capture is not null)
        {
            capture.Failure = failure;
            capture.FailureKind = kind;
            capture.Publish(CaptureState.Failed);
        }
    }

    /// <summary>Ends an exchange that the proxy stopping cut short, which is neither side's fault.</summary>
    public static void FailProxyStopped(ExchangeCapture? capture)
    {
        Fail(capture, CapturedExchange.ProxyStoppedFailure);
    }

    public static async Task WriteAsync(
        Stream output, ExchangeCapture? capture, int statusCode, string failure, CancellationToken cancellationToken,
        FailureKind? kind = null)
    {
        if (capture is not null)
        {
            capture.StatusCode = statusCode;
            capture.ResponseHeaders = [new CapturedHeader("Content-Type", "text/plain; charset=utf-8")];
        }

        Fail(capture, failure, kind);
        var reason = statusCode switch
        {
            502 => "Bad Gateway",
            504 => "Gateway Timeout",
            508 => "Loop Detected",
            _ => "Bad Request"
        };
        var body = Encoding.UTF8.GetBytes(failure + "\n");
        var head = string.Create(CultureInfo.InvariantCulture,
            $"HTTP/1.1 {statusCode} {reason}\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        try
        {
            await output.WriteAsync(Encoding.ASCII.GetBytes(head), cancellationToken);
            await output.WriteAsync(body, cancellationToken);
            await output.FlushAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException)
        {
            // The capture remains available if the client has already disconnected.
        }
    }
}
