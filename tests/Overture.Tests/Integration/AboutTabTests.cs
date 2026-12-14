using Avalonia.Controls;
using Avalonia.Headless;
using Overture.Desktop.Views;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

[IntegrationTest]
[NotInParallel(DesktopTests.Key)]
public sealed class AboutTabTests
{
    [Test]
    public async Task AboutShowsTheVersionAndTheLicenses(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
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
        var window = new MainWindow(DesktopTests.Data, new FakeCertificateTrust());
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.TrySetResult();
        window.Show();
        try
        {
            var tabs = DesktopTests.Find<TabControl>(window, "WorkspaceTabs");
            tabs.SelectedItem = DesktopTests.Find<TabItem>(window, "AboutTab");
            window.UpdateLayout();

            var about = window.Model.About;
            await Assert.That(DesktopTests.Find<SelectableTextBlock>(window, "AboutDetails").Text).IsEqualTo(about.Details);
            await Assert.That(about.Details).StartsWith($"Overture {about.Version} · .NET ");
            await Assert.That(DesktopTests.Find<ItemsControl>(window, "ThirdPartyList").ItemCount).IsEqualTo(about.ThirdParty.Count);
        }
        finally
        {
            window.Close();
        }

        await closed.Task.WaitAsync(cancellationToken);
        return true;
    }
}
