using Microsoft.AspNetCore.Http;
using Overture.Contracts;

namespace Overture.Proxy;

/// <summary>
/// Turns requests that Kestrel's HTTP parser rejects into captures. Kestrel answers those with 400 before the
/// forwarder runs and reports them only through its logs, so without this a misbehaving client would see an
/// error that Overture never shows. The reason goes into the capture, never into diagnostics, because it can
/// quote the request.
/// </summary>
internal sealed class RejectedRequestCapture(CaptureOutbox outbox) : ILoggerProvider, ILogger
{
    public const string Method = "—";
    public const string Url = "(request rejected before forwarding)";

    public ILogger CreateLogger(string categoryName)
    {
        return this;
    }

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull
    {
        return null;
    }

    public bool IsEnabled(LogLevel logLevel)
    {
        return true;
    }

    public void Log<TState>(
        LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (exception is not BadHttpRequestException rejected || !outbox.IsRecording)
        {
            return;
        }

        var capture = new ExchangeCapture(outbox, CaptureKind.Http, Method, Url)
        {
            StatusCode = rejected.StatusCode,
            Failure = $"Overture could not read this request, so it answered {rejected.StatusCode} without forwarding " +
                $"it. The HTTP parser reported: {rejected.Message}"
        };
        capture.Publish(CaptureState.Failed);
    }

    public void Dispose()
    {
    }
}
