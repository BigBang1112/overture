namespace Overture.Proxy;

/// <summary>
/// Proxy diagnostics. Messages carry counts, ports and exception type names only: never captured URLs, headers,
/// bodies or exception messages, which can contain them.
/// </summary>
internal static partial class ProxyLog
{
    [LoggerMessage(1, LogLevel.Information, "Proxy listening on loopback port {ProxyPort} with sample server on port {SamplePort}")]
    public static partial void Listening(ILogger logger, int proxyPort, int samplePort);

    [LoggerMessage(2, LogLevel.Information, "Proxy stopping because {Reason}")]
    public static partial void Stopping(ILogger logger, string reason);

    [LoggerMessage(3, LogLevel.Information, "Recording {State}")]
    public static partial void RecordingChanged(ILogger logger, string state);

    [LoggerMessage(4, LogLevel.Warning, "Dropped {Count} captures because the desktop did not keep up")]
    public static partial void CapturesDropped(ILogger logger, long count);

    [LoggerMessage(5, LogLevel.Error, "Forwarding failed unexpectedly with {ExceptionType}")]
    public static partial void ForwardingFailed(ILogger logger, string? exceptionType);

    [LoggerMessage(6, LogLevel.Error, "Tunnel relay failed unexpectedly with {ExceptionType}")]
    public static partial void TunnelFailed(ILogger logger, string? exceptionType);

    [LoggerMessage(7, LogLevel.Error, "Desktop channel failed with {ExceptionType}")]
    public static partial void ChannelFailed(ILogger logger, string? exceptionType);
}
