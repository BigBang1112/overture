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

    [LoggerMessage(13, LogLevel.Information, "Rules worker started with process id {ProcessId}")]
    public static partial void RuleWorkerStarted(ILogger logger, int processId);

    [LoggerMessage(14, LogLevel.Information, "Rules worker exited with code {ExitCode}")]
    public static partial void RuleWorkerExited(ILogger logger, int exitCode);

    [LoggerMessage(15, LogLevel.Warning, "Restarting the rules worker because {Reason}")]
    public static partial void RuleWorkerRestarting(ILogger logger, string reason);

    [LoggerMessage(16, LogLevel.Error, "Rules worker failed: {Failure}")]
    public static partial void RuleWorkerFailed(ILogger logger, string? failure);

    [LoggerMessage(17, LogLevel.Error, "Rules worker channel failed with {ExceptionType}")]
    public static partial void RuleWorkerChannelFailed(ILogger logger, string? exceptionType);

    [LoggerMessage(18, LogLevel.Information, "Rules script version {Version} loaded: {Succeeded}")]
    public static partial void RulesLoaded(ILogger logger, int version, bool succeeded);

    [LoggerMessage(19, LogLevel.Information, "Rules turned off")]
    public static partial void RulesStopped(ILogger logger);

    [LoggerMessage(20, LogLevel.Warning, "Could not create a file for a body offered to rules: {ExceptionType}")]
    public static partial void RuleBodyFileFailed(ILogger logger, string? exceptionType);

    [LoggerMessage(21, LogLevel.Warning, "Reached {MaxConnections} open client connections, new ones wait until one closes")]
    public static partial void ConnectionLimitReached(ILogger logger, int maxConnections);

    [LoggerMessage(22, LogLevel.Warning, "Dropped a {EventType} event too large to send to the desktop")]
    public static partial void EventTooLarge(ILogger logger, string eventType);

    [LoggerMessage(23, LogLevel.Information, "Throttling set to {AllHosts} for all hosts, with {HostRuleCount} host rules")]
    public static partial void ThrottlingChanged(ILogger logger, string allHosts, int hostRuleCount);
}
