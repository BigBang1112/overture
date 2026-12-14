using Avalonia.Controls;
using Avalonia.Headless;
using Microsoft.Extensions.Logging.Abstractions;
using Overture.Contracts;
using Overture.Desktop;
using Overture.Desktop.Views;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

[IntegrationTest]
[NotInParallel(DesktopTests.Key)]
public sealed class SingleDesktopTests
{
    [Test]
    public async Task SecondAppBringsTheRunningWindowBackAndStartsItselfOnceThatOneHasClosed(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(120));
        DesktopTests.UseFreshSettings();

        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        try
        {
            await session.Dispatch(() => VerifyAsync(timeout.Token), timeout.Token);
        }
        finally
        {
            await Task.Run(session.Dispose, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task<bool> VerifyAsync(CancellationToken cancellationToken)
    {
        var data = DesktopTests.Data;

        // Stands in for the lock the app takes before it opens the running window.
        using (var running = DesktopLock.TryTake(data))
        {
            await Assert.That(running).IsNotNull();
            var window = new MainWindow(DesktopTests.Data, new FakeCertificateTrust());
            var closed = new TaskCompletionSource();
            window.Closed += (_, _) => closed.TrySetResult();
            window.Show();
            window.WindowState = WindowState.Maximized;
            window.WindowState = WindowState.Minimized;
            try
            {
                // The second app finds the lock held, asks the running window to come back, and is told to exit.
                var second = await DesktopLock.TakeOrHandOverAsync(data, NullLogger.Instance, cancellationToken);
                await Assert.That(second).IsNull();
                await Assert.That(window.WindowState).IsEqualTo(WindowState.Maximized);
            }
            finally
            {
                window.Close();
            }

            await closed.Task.WaitAsync(cancellationToken);
        }

        using var next = await DesktopLock.TakeOrHandOverAsync(data, NullLogger.Instance, cancellationToken);
        await Assert.That(next).IsNotNull();
        return true;
    }
}
