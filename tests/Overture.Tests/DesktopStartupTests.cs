using Avalonia;
using Avalonia.Headless;
using Overture.Desktop;
using Overture.Desktop.Views;

namespace Overture.Tests;

public sealed class DesktopStartupTests
{
    [Test]
    public async Task MainWindowLoads(CancellationToken cancellationToken)
    {
        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        string? title;

        try
        {
            title = await session.Dispatch(() =>
            {
                var window = new MainWindow();
                window.Show();
                window.Close();

                return window.Title;
            }, cancellationToken);
        }
        finally
        {
            // Dispatch can resume on the UI thread, which Dispose waits to exit.
            await Task.Run(session.Dispose, CancellationToken.None).ConfigureAwait(false);
        }

        await Assert.That(title).IsEqualTo("Overture");
    }

    private static class HeadlessApp
    {
        public static AppBuilder BuildAvaloniaApp()
        {
            return AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
        }
    }
}
