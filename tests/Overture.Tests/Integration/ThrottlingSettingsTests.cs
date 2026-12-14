using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Overture.Desktop.Capture;
using Overture.Desktop.Views;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

[IntegrationTest]
[NotInParallel(DesktopTests.Key)]
public sealed class ThrottlingSettingsTests
{
    [Test]
    public async Task APresetTurnsThrottlingOnAndTheToolbarSaysSoUntilTheNextRun(CancellationToken cancellationToken)
    {
        DesktopTests.UseFreshSettings();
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
        var (first, firstClosed) = Open();
        var tabs = DesktopTests.Find<TabControl>(first, "WorkspaceTabs");
        var indicator = DesktopTests.Find<Button>(first, "ThrottlingIndicator");
        await Assert.That(indicator.IsEffectivelyVisible).IsFalse();

        tabs.SelectedItem = DesktopTests.Find<TabItem>(first, "SettingsTab");
        Settle(first);
        var section = DesktopTests.Find<Control>(first, "ThrottlingSection");
        var slow3G = section.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Slow 3G"));
        Invoke(slow3G);
        Settle(first);
        await Assert.That(DesktopTests.Find<TextBlock>(section, "ThrottlingStatus").Text!).StartsWith("On. All hosts: 2,000 ms");
        await Assert.That(DesktopTests.Find<Button>(section, "ToggleThrottlingButton").Content).IsEqualTo("Turn off");

        // The toolbar points out the slow network from the Capture tab, and leads back to its settings.
        tabs.SelectedItem = DesktopTests.Find<TabItem>(first, "CaptureTab");
        Settle(first);
        await Assert.That(indicator.IsEffectivelyVisible).IsTrue();
        DesktopTests.Click(first, "ThrottlingIndicator");
        Settle(first);
        await Assert.That((tabs.SelectedItem as TabItem)?.Name).IsEqualTo("SettingsTab");
        first.Close();
        await firstClosed.WaitAsync(cancellationToken);

        // The limits are remembered, but the next run starts at full speed.
        var (second, secondClosed) = Open();
        var throttling = ((CaptureViewModel)second.DataContext!).Throttling!;
        await Assert.That(throttling.IsEnabled).IsFalse();
        await Assert.That(throttling.LatencyText).IsEqualTo("2000");
        await Assert.That(DesktopTests.Find<Button>(second, "ThrottlingIndicator").IsEffectivelyVisible).IsFalse();
        second.Close();
        await secondClosed.WaitAsync(cancellationToken);
        return true;
    }

    private static (MainWindow Window, Task Closed) Open()
    {
        var window = new MainWindow(new FakeCertificateTrust());
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.TrySetResult();
        window.Show();
        Settle(window);
        return (window, closed.Task);
    }

    private static void Invoke(Button button)
    {
        if (ControlAutomationPeer.CreatePeerForElement(button) is not IInvokeProvider invoker)
        {
            throw new InvalidOperationException("The button has no automation invoke action.");
        }

        invoker.Invoke();
    }

    private static void Settle(Window window)
    {
        for (var pass = 0; pass < 3; pass++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }
}
