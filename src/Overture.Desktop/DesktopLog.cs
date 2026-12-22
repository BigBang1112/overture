namespace Overture.Desktop;

/// <summary>
/// Desktop diagnostics. Messages carry counts, process ids, ports and exception type names only: never captured
/// URLs, headers, bodies or exception messages, which can contain them.
/// </summary>
internal static partial class DesktopLog
{
    [LoggerMessage(1, LogLevel.Information, "Overture desktop starting, version {Version}")]
    public static partial void Starting(ILogger logger, string? version);

    [LoggerMessage(2, LogLevel.Information, "Overture desktop stopping")]
    public static partial void Stopping(ILogger logger);

    [LoggerMessage(3, LogLevel.Information, "Started proxy process {ProcessId}")]
    public static partial void ProxyStarted(ILogger logger, int processId);

    [LoggerMessage(4, LogLevel.Information, "Proxy listening on loopback port {ProxyPort}")]
    public static partial void ProxyListening(ILogger logger, int proxyPort);

    [LoggerMessage(5, LogLevel.Information, "Proxy process exited with code {ExitCode}")]
    public static partial void ProxyExited(ILogger logger, int exitCode);

    [LoggerMessage(6, LogLevel.Error, "Proxy channel failed with {ExceptionType}")]
    public static partial void ProxyChannelFailed(ILogger logger, string? exceptionType);

    [LoggerMessage(7, LogLevel.Warning, "Proxy wrote {LineCount} unstructured stderr lines, omitted to keep captured data out of logs")]
    public static partial void UnstructuredProxyOutput(ILogger logger, int lineCount);

    [LoggerMessage(8, LogLevel.Warning, "Proxy dropped {Count} captures")]
    public static partial void CapturesDropped(ILogger logger, long count);

    [LoggerMessage(9, LogLevel.Error, "Background operation failed with {ExceptionType}")]
    public static partial void BackgroundOperationFailed(ILogger logger, string? exceptionType);

    [LoggerMessage(10, LogLevel.Warning, "Test capture failed with {ExceptionType}")]
    public static partial void TestCaptureFailed(ILogger logger, string? exceptionType);

    [LoggerMessage(11, LogLevel.Warning, "Reading or writing settings failed with {ExceptionType}")]
    public static partial void SettingsFailed(ILogger logger, string? exceptionType);

    [LoggerMessage(12, LogLevel.Warning, "Changing certificate trust failed with {ExceptionType}")]
    public static partial void TrustChangeFailed(ILogger logger, string? exceptionType);

    [LoggerMessage(13, LogLevel.Warning, "Proxy could not listen on loopback port {ProxyPort}")]
    public static partial void ProxyListenFailed(ILogger logger, int proxyPort);

    [LoggerMessage(14, LogLevel.Warning, "Reading or writing the rules script failed with {ExceptionType}")]
    public static partial void RulesStorageFailed(ILogger logger, string? exceptionType);

    [LoggerMessage(15, LogLevel.Warning, "The agent endpoint couldn't listen, failing with {ExceptionType}")]
    public static partial void AgentEndpointFailed(ILogger logger, string? exceptionType);

    [LoggerMessage(16, LogLevel.Debug, "An agent connection ended early with {ExceptionType}")]
    public static partial void AgentExchangeFailed(ILogger logger, string? exceptionType);

    [LoggerMessage(17, LogLevel.Information, "Another Overture app is running, so this one brought it to the front and exited")]
    public static partial void HandedOverToRunningDesktop(ILogger logger);

    [LoggerMessage(18, LogLevel.Warning, "Another Overture app holds the lock but didn't come to the front ({Reason}), so this one exited")]
    public static partial void RunningDesktopDidNotAnswer(ILogger logger, string reason);

    [LoggerMessage(19, LogLevel.Information, "Checking for updates failed with {ExceptionType}")]
    public static partial void UpdateCheckFailed(ILogger logger, string? exceptionType);

    [LoggerMessage(20, LogLevel.Information, "Downloaded update {Version}")]
    public static partial void UpdateDownloaded(ILogger logger, string version);

    [LoggerMessage(21, LogLevel.Information, "Installing update {Version} after exit, restarting: {Restart}")]
    public static partial void InstallingUpdate(ILogger logger, string version, bool restart);

    [LoggerMessage(22, LogLevel.Warning, "Starting the update installer failed with {ExceptionType}")]
    public static partial void UpdateInstallFailed(ILogger logger, string? exceptionType);

    [LoggerMessage(23, LogLevel.Warning, "Saving the body of a request to resend failed with {ExceptionType}")]
    public static partial void ResendBodyFailed(ILogger logger, string? exceptionType);

    [LoggerMessage(24, LogLevel.Warning, "Saving a HAR file failed with {ExceptionType}")]
    public static partial void HarExportFailed(ILogger logger, string? exceptionType);

    [LoggerMessage(25, LogLevel.Warning, "Saving, reading or deleting kept captures failed with {ExceptionType}")]
    public static partial void CaptureHistoryFailed(ILogger logger, string? exceptionType);

    [LoggerMessage(26, LogLevel.Warning, "Skipped {Count} kept captures that could not be read")]
    public static partial void SavedCapturesSkipped(ILogger logger, int count);
}
