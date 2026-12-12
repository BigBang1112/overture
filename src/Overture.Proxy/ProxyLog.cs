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

    [LoggerMessage(8, LogLevel.Information, "HTTPS inspection {State} with {ExcludedHostCount} excluded hosts")]
    public static partial void InspectionChanged(ILogger logger, string state, int excludedHostCount);

    [LoggerMessage(9, LogLevel.Information, "Created a new local certificate authority")]
    public static partial void AuthorityCreated(ILogger logger);

    [LoggerMessage(10, LogLevel.Information, "Deleted the local certificate authority")]
    public static partial void AuthorityDeleted(ILogger logger);

    [LoggerMessage(11, LogLevel.Error, "Certificate authority storage failed with {ExceptionType}")]
    public static partial void AuthorityStorageFailed(ILogger logger, string? exceptionType);

    [LoggerMessage(12, LogLevel.Error, "Could not listen on loopback port {Port}: {ExceptionType}")]
    public static partial void ListenFailed(ILogger logger, int port, string? exceptionType);
}
