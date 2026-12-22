using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Overture.Desktop.Styles;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

[IntegrationTest]
[NotInParallel(DesktopTests.Key)]
public sealed class ExpanderTests
{
    [Test]
    public async Task ExpandersSlideOpenAndShut(CancellationToken cancellationToken)
    {
        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        try
        {
            await session.Dispatch(() => VerifyAsync(cancellationToken), cancellationToken);
        }
        finally
        {
            await Task.Run(session.Dispose, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task<bool> VerifyAsync(CancellationToken cancellationToken)
    {
        var expander = new Expander { Header = "Details", Content = new Border { Height = 200 } };
        var window = new Window { Width = 400, Height = 500, Content = new StackPanel { Children = { expander } } };
        window.Show();
        try
        {
            window.UpdateLayout();
            var reveal = expander.GetVisualDescendants().OfType<Reveal>().Single();
            await Assert.That(reveal.Bounds.Height).IsEqualTo(0);
            await Assert.That(reveal.Child!.IsVisible).IsFalse();

            expander.IsExpanded = true;
            await Assert.That(await SlidesAsync()).IsTrue();
            await Assert.That(reveal.Bounds.Height).IsGreaterThan(200);
            await Assert.That(reveal.Child.IsVisible).IsTrue();

            expander.IsExpanded = false;
            await Assert.That(reveal.Child.IsVisible).IsTrue();
            await Assert.That(await SlidesAsync()).IsTrue();
            await Assert.That(reveal.Bounds.Height).IsEqualTo(0);
            await Assert.That(reveal.Child.IsVisible).IsFalse();

            // Lets the animation run well past its end, and returns whether it passed through heights in between.
            async Task<bool> SlidesAsync()
            {
                var slid = false;
                var end = DateTime.UtcNow + Reveal.Duration * 3;
                while (DateTime.UtcNow < end)
                {
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    slid |= reveal.Bounds.Height is > 1 and < 199;
                    await Task.Delay(5, cancellationToken);
                }

                return slid;
            }
        }
        finally
        {
            window.Close();
        }

        return true;
    }
}
