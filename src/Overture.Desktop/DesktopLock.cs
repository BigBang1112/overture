using System.Diagnostics;
using Overture.Contracts;
using Overture.Contracts.Agents;

namespace Overture.Desktop;

/// <summary>
/// Keeps one Overture desktop per user, so agents and the user see the same captures and settings. The running app
/// holds a lock file in the data folder, which the operating system releases when the app exits, even after a crash.
/// </summary>
internal sealed class DesktopLock : IDisposable
{
    private const string FileName = "desktop.lock";

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(5);

    /// <summary>How long a second app keeps trying while the running one is still starting or is closing.</summary>
    private static readonly TimeSpan HandOverTimeout = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(250);

    private readonly FileStream _file;

    private DesktopLock(FileStream file)
    {
        _file = file;
    }

    /// <summary>Takes the lock, or returns null while another app holds it.</summary>
    public static DesktopLock? TryTake(DataFolder data)
    {
        Directory.CreateDirectory(data.Root);
        try
        {
            return new DesktopLock(new FileStream(
                Path.Combine(data.Root, FileName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// Takes the lock, or asks the running app to bring its window to the front. Null means this app should exit:
    /// the running one answered, or it held the lock without answering until the time ran out.
    /// </summary>
    public static async Task<DesktopLock?> TakeOrHandOverAsync(
        DataFolder data, ILogger logger, CancellationToken cancellationToken)
    {
        var waited = Stopwatch.StartNew();
        DesktopLock? taken = null;
        try
        {
            while (true)
            {
                taken = TryTake(data);
                if (taken is not null)
                {
                    // The caller owns the lock now.
                    var result = taken;
                    taken = null;
                    return result;
                }

                // This app is the one the user just started, so it may pass the right to take the foreground on.
                if (OperatingSystem.IsWindows())
                {
                    NativeMethods.AllowAnyProcessToTakeForeground();
                }

                var activate = AgentPipeClient.SendAsync(
                    AgentPipe.NameFor(data), new ActivateRequest(), ConnectTimeout, AnswerTimeout, cancellationToken);
                switch (await activate)
                {
                    case AgentDone:
                        DesktopLog.HandedOverToRunningDesktop(logger);
                        return null;
                    case AgentError error:
                        // Such as a running app that doesn't respond, or one of another version.
                        DesktopLog.RunningDesktopDidNotAnswer(logger, error.Code.ToString());
                        return null;
                }

                if (waited.Elapsed >= HandOverTimeout)
                {
                    DesktopLog.RunningDesktopDidNotAnswer(logger, "Timeout");
                    return null;
                }

                await Task.Delay(RetryDelay, cancellationToken);
            }
        }
        finally
        {
            taken?.Dispose();
        }
    }

    public void Dispose()
    {
        _file.Dispose();
    }
}
