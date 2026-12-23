using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Overture.Contracts;
using Overture.Contracts.Captures;
using Overture.Desktop.Capture;
using Overture.Desktop.Inspection;
using Overture.Desktop.Views;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

[IntegrationTest]
[NotInParallel(DesktopTests.Key)]
public sealed class InspectionSetupTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task FirstRunSetupTrustsInspectsAndRemoves(bool declineFirstTrustRequest, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);

        // Start as a first run: no saved choices and no certificate authority.
        DesktopTests.UseFreshSettings();

        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        try
        {
            await session.Dispatch(() => VerifySetupAsync(origin, declineFirstTrustRequest, timeout.Token), timeout.Token);
        }
        finally
        {
            await Task.Run(session.Dispose, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken cancellationToken)
    {
        while (!condition())
        {
            await Task.Delay(20, cancellationToken);
        }
    }

    private static async Task<bool> ReadSavedEnabledAsync(CancellationToken cancellationToken)
    {
        await using var settings = File.OpenRead(DesktopTests.Data.Settings);
        using var document = await JsonDocument.ParseAsync(settings, cancellationToken: cancellationToken);
        return document.RootElement.TryGetProperty("inspectionEnabled", out var enabled) && enabled.GetBoolean();
    }

    private static async Task<bool> VerifySetupAsync(
        LoopbackOrigin origin, bool declineFirstTrustRequest, CancellationToken cancellationToken)
    {
        var trust = new FakeCertificateTrust(declineFirstTrustRequest);
        var window = new MainWindow(DesktopTests.Data, trust);
        var model = window.Model;
        var captures = model.Captures;
        var inspection = model.Inspection;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.TrySetResult();
        window.Show();

        try
        {
            await WaitUntilAsync(() => inspection.CanAct, cancellationToken);
            var proxyAddress = new Uri(model.Proxy.ProxyAddress!);

            // First run offers setup next to the capture list.
            await Assert.That(inspection.ShowSetupOffer).IsTrue();
            await Assert.That(inspection.NeedsSetup).IsTrue();
            await Assert.That(inspection.StatusText).IsEqualTo(InspectionViewModel.TunneledText);
            await Assert.That(DesktopTests.Find<Button>(window, "DismissInspectionButton").IsEffectivelyVisible).IsTrue();

            var workspace = DesktopTests.Find<TabControl>(window, "WorkspaceTabs");
            var settings = DesktopTests.Find<TabItem>(workspace, "SettingsTab");
            DesktopTests.Click(window, "InspectionSettingsButton");
            await WaitUntilAsync(() => ReferenceEquals(workspace.SelectedItem, settings), cancellationToken);
            window.UpdateLayout();
            var settingsScroll = DesktopTests.Find<ScrollViewer>(settings, "SettingsScrollViewer");
            var section = DesktopTests.Find<InspectionSettingsView>(settings, "InspectionSection");
            await WaitUntilAsync(() => settingsScroll.Offset.Y > 0 &&
                section.TranslatePoint(default, settingsScroll) is { Y: >= 0 and <= 12 }, cancellationToken);

            DesktopTests.Click(window, "SetUpInspectionButton");
            if (declineFirstTrustRequest)
            {
                await WaitUntilAsync(
                    () => trust.TrustRequests == 1 && inspection.IsTrusted == false && inspection.CanAct,
                    cancellationToken);
                await Assert.That(inspection.IsEnabled).IsFalse();
                await Assert.That(await ReadSavedEnabledAsync(cancellationToken)).IsFalse();

                DesktopTests.Click(window, "TrustCertificateButton");
                await WaitUntilAsync(() => inspection.IsTrusted == true, cancellationToken);
                await Assert.That(inspection.IsEnabled).IsFalse();
                DesktopTests.Click(window, "ToggleInspectionButton");
            }

            await WaitUntilAsync(() => inspection.IsEnabled && inspection.CanAct, cancellationToken);
            await Assert.That(trust.TrustRequests).IsEqualTo(declineFirstTrustRequest ? 2 : 1);
            await Assert.That(inspection.IsTrusted == true).IsTrue();
            await Assert.That(inspection.StatusText).IsEqualTo("On");
            await Assert.That(inspection.TrustText).IsEqualTo("Trusted by this system");
            await Assert.That(await ReadSavedEnabledAsync(cancellationToken)).IsTrue();
            var authority = inspection.Authority!;
            await Assert.That(File.Exists(authority.CertificatePath)).IsTrue();

            // HTTPS through the proxy is now decrypted and shown with its TLS details.
            using (var overtureRoot = X509Certificate2.CreateFromPem(await File.ReadAllTextAsync(authority.CertificatePath, cancellationToken)))
            using (var client = TestClients.Create(proxyAddress, overtureRoot))
            {
                await Assert.That(await client.GetStringAsync(origin.Https("/json"), cancellationToken)).Contains("hello");
            }

            var url = origin.Https("/json").AbsoluteUri;
            await WaitUntilAsync(
                () => captures.Requests.Any(item => item.Url == url && item.Capture.State == CaptureState.Completed),
                cancellationToken);
            captures.SelectedRequest = captures.Requests.First(item => item.Url == url);
            var fields = captures.Inspector!.Fields.ToDictionary(field => field.Label, field => field.Value);
            await Assert.That(fields["TLS with client"]).StartsWith("TLS 1.");
            await Assert.That(fields["TLS with server"]).StartsWith("TLS 1.");
            await Assert.That(fields.ContainsKey("TLS handshake with server")).IsTrue();
            await Assert.That(fields.ContainsKey("Key exchange")).IsFalse();

            // Exclusions are saved through the proxy and remembered.
            inspection.ExcludedHostsText = "*.internal.test\nlocalhost";
            DesktopTests.Click(window, "SaveExclusionsButton");
            await WaitUntilAsync(() => inspection.CanAct && inspection.Message?.StartsWith("Exclusions saved", StringComparison.Ordinal) == true, cancellationToken);
            await Assert.That(inspection.ExcludedHostsText).IsEqualTo("*.internal.test\nlocalhost");

            inspection.InvalidCertificateHostsText = "Old.Example.test";
            DesktopTests.Click(window, "SaveInvalidCertificateHostsButton");
            await WaitUntilAsync(() => inspection.CanAct && inspection.InvalidCertificateHostsText == "old.example.test", cancellationToken);
            await Assert.That(inspection.ExcludedHostsText).IsEqualTo("*.internal.test\nlocalhost");

            // Removing stops trusting the authority first, then deletes it and turns inspection off.
            DesktopTests.Click(window, "RemoveCertificateButton");
            await WaitUntilAsync(() => inspection.NeedsSetup && inspection.CanAct, cancellationToken);
            await Assert.That(trust.RemovalRequests).IsEqualTo(1);
            await Assert.That(inspection.IsEnabled).IsFalse();
            await Assert.That(inspection.StatusText).IsEqualTo(InspectionViewModel.TunneledText);
            await Assert.That(File.Exists(authority.CertificatePath)).IsFalse();
            await Assert.That(await ReadSavedEnabledAsync(cancellationToken)).IsFalse();
        }
        finally
        {
            window.Close();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(6), CancellationToken.None);
        }

        return true;
    }
}
