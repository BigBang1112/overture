namespace Overture.Desktop;

internal static class TaskExtensions
{
    /// <summary>
    /// Lets a task run without awaiting it, and logs its failure by exception type instead of leaving it unobserved.
    /// </summary>
    public static void Forget(this Task task, ILogger logger)
    {
        // The continuation is the observer; nothing awaits it by design.
#pragma warning disable VSTHRD110
        task.ContinueWith(
            static (completed, state) => DesktopLog.BackgroundOperationFailed(
                (ILogger)state!, completed.Exception?.InnerException?.GetType().FullName),
            logger,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
#pragma warning restore VSTHRD110
    }
}
