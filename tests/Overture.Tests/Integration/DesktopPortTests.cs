using System.Globalization;
using System.Net.Sockets;
using System.Net;
using Avalonia.Controls;
using Avalonia.Headless;
using Overture.Contracts;
using Overture.Contracts.Captures;
using Overture.Desktop.Capture;
using Overture.Desktop.Settings;
using Overture.Desktop.Views;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

[IntegrationTest]
[NotInParallel(DesktopTests.Key)]
public sealed class DesktopPortTests
{
    [Test]
    public async Task ChangingThePortRestartsTheProxyAndKeepsCaptures(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        DesktopTests.UseFreshSettings();

        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        try
        {
            await session.Dispatch(() => VerifyPortChangesAsync(timeout.Token), timeout.Token);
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

    private static async Task<bool> VerifyPortChangesAsync(CancellationToken cancellationToken)
    {
        var window = new MainWindow(new FakeCertificateTrust());
        var model = window.Model;
        var captures = model.Captures;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.TrySetResult();
        window.Show();

        try
        {
            // The desktop listens on the saved port.
            var savedPort = model.Proxy.Port;
            await WaitUntilAsync(() => model.Proxy.ProxyAddress is not null, cancellationToken);
            await Assert.That(model.Proxy.ProxyAddress).IsEqualTo($"http://127.0.0.1:{savedPort}/");
            await window.ProxyActions.TestCaptureAsync();
            await WaitUntilAsync(() => captures.Requests.Count == 1 && captures.Requests[0].Capture.State == CaptureState.Completed, cancellationToken);

            var workspace = DesktopTests.Find<TabControl>(window, "WorkspaceTabs");
            workspace.SelectedItem = DesktopTests.Find<TabItem>(workspace, "SettingsTab");
            window.UpdateLayout();
            var portBox = DesktopTests.Find<TextBox>(window, "PortBox");

            // A port in use is explained, and nothing else is picked silently.
            using (var occupant = new TcpListener(IPAddress.Loopback, 0))
            {
                occupant.Start();
                var busyPort = ((IPEndPoint)occupant.LocalEndpoint).Port;
                ApplyPort(busyPort);
                await WaitUntilAsync(() => model.Proxy.ListeningText.StartsWith("Stopped", StringComparison.Ordinal), cancellationToken);
                await Assert.That(model.Proxy.ListeningText).IsEqualTo($"Stopped · port {busyPort} is unavailable");
                await Assert.That(model.Notice).Contains("already in use");
                await Assert.That(model.Proxy.ProxyAddress).IsNull();
            }

            // Choosing another port restarts the proxy and keeps the earlier captures.
            var newPort = DesktopTests.FreePort();
            ApplyPort(newPort);
            await WaitUntilAsync(() => model.Proxy.ProxyAddress is not null, cancellationToken);
            await Assert.That(model.Proxy.ProxyAddress).IsEqualTo($"http://127.0.0.1:{newPort}/");
            var legacySettings = DesktopTests.Find<LegacyWindowsProxyView>(window, "LegacyWindowsProxySettings");
            await Assert.That(legacySettings.IsEffectivelyVisible).IsEqualTo(OperatingSystem.IsWindows());
            if (OperatingSystem.IsWindows())
            {
                var legacyHost = DesktopTests.Find<SelectableTextBlock>(legacySettings, "LegacyProxyHost");
                var legacyPort = DesktopTests.Find<SelectableTextBlock>(legacySettings, "LegacyProxyPort");
                await Assert.That(legacyHost.Text).IsEqualTo("127.0.0.1");
                await Assert.That(legacyPort.Text).IsEqualTo(newPort.ToString(CultureInfo.CurrentCulture));
            }

            await Assert.That(model.Notice).IsNull();
            await window.ProxyActions.TestCaptureAsync();
            await WaitUntilAsync(() => captures.Requests.Count == 2 && captures.Requests.All(item => item.Capture.State == CaptureState.Completed), cancellationToken);
            await Assert.That(captures.Requests.Select(item => item.Capture.Id).Distinct().Count()).IsEqualTo(2);

            ApplyPort(0);
            await WaitUntilAsync(() => model.Proxy.PortError is not null, cancellationToken);
            await Assert.That(model.Proxy.Port).IsEqualTo(newPort);

            void ApplyPort(int port)
            {
                portBox.Text = port.ToString(CultureInfo.InvariantCulture);
                DesktopTests.Click(window, "ApplyProxyPortButton");
            }
        }
        finally
        {
            window.Close();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(6), CancellationToken.None);
        }

        // The new port is remembered for the next run.
        var settings = await File.ReadAllTextAsync(Path.Combine(OvertureDirectories.Data, "settings.json"), cancellationToken);
        await Assert.That(settings).Contains($"\"proxyPort\": {model.Proxy.Port}");
        return true;
    }
}
