using Avalonia.Animation;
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

            var transition = reveal.Transitions!.OfType<DoubleTransition>().Single();

            // Too slow to finish, so a busy machine can't skip the heights in between
            transition.Duration = TimeSpan.FromMinutes(1);
            expander.IsExpanded = true;
            await WaitUntilAsync(() => reveal.Bounds.Height is > 1 and < 199);
            await Assert.That(reveal.Child.IsVisible).IsTrue();

            transition.Duration = Reveal.Duration;
            expander.IsExpanded = false;
            await WaitUntilAsync(() => reveal.Bounds.Height == 0 && !reveal.Child.IsVisible);

            expander.IsExpanded = true;
            await WaitUntilAsync(() => reveal.Bounds.Height > 200);
            await Assert.That(reveal.Child.IsVisible).IsTrue();

            transition.Duration = TimeSpan.FromMinutes(1);
            expander.IsExpanded = false;
            await WaitUntilAsync(() => reveal.Bounds.Height is > 1 and < 199);
            await Assert.That(reveal.Child.IsVisible).IsTrue();

            async Task WaitUntilAsync(Func<bool> condition)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                while (!condition())
                {
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    await Task.Delay(5, timeout.Token);
                }
            }
        }
        finally
        {
            window.Close();
        }

        return true;
    }
}
