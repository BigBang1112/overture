using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Styling;
using Overture.Contracts.Captures;
using Overture.Desktop.Capture;
using Overture.Desktop.Views;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

[IntegrationTest]
[NotInParallel(DesktopTests.Key)]
public sealed class HttpCaptureTests
{
    [Test]
    public async Task CaptureAppearsInDesktopWithInspector(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        DesktopTests.UseFreshSettings();

        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        try
        {
            await session.Dispatch(() => VerifyDesktopCaptureAsync(origin, timeout.Token), timeout.Token);
        }
        finally
        {
            // Dispatch can resume on the UI thread, which Dispose waits to exit.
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

    private static async Task<bool> VerifyDesktopCaptureAsync(LoopbackOrigin origin, CancellationToken cancellationToken)
    {
        var window = new MainWindow(new FakeCertificateTrust());
        var captures = (CaptureViewModel)window.DataContext!;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.TrySetResult();
        window.Show();

        try
        {
            await WaitUntilAsync(() => captures.ProxyAddress is not null || captures.ListeningText.StartsWith("Stopped", StringComparison.Ordinal), cancellationToken);
            var proxyAddress = new Uri(captures.ProxyAddress ?? throw new InvalidOperationException(captures.ListeningText));
            await Assert.That(captures.IsRecording).IsTrue();
            await Assert.That(captures.Inspection.StatusText).StartsWith("Off");

            using var handler = new SocketsHttpHandler { Proxy = new WebProxy(proxyAddress, BypassOnLocal: false) };
            using var client = new HttpClient(handler, disposeHandler: false);
            var target = origin.Http("/sample" + LoopbackOrigin.SampleQuery);
            using (var request = new HttpRequestMessage(HttpMethod.Get, target))
            {
                request.Headers.Add("X-Request", "capture-test");
                request.Headers.Connection.Add("X-Hop");
                request.Headers.Add("X-Hop", "do not forward");

                using var response = await client.SendAsync(request, cancellationToken);
                await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);
                await Assert.That(response.Headers.GetValues("X-Origin").Single()).IsEqualTo("loopback");
                await Assert.That(await response.Content.ReadAsStringAsync(cancellationToken)).IsEqualTo(LoopbackOrigin.SampleBody);
            }

            await WaitUntilAsync(() => captures.Sessions.Any(item => item.Capture.State == CaptureState.Completed), cancellationToken);

            var list = DesktopTests.Find<ListBox>(window, "SessionList");
            list.SelectedItem = captures.Sessions.Single(item => item.Url == target.AbsoluteUri);
            var inspector = captures.Inspector ?? throw new InvalidOperationException("Selecting a row did not open the inspector.");
            await Assert.That(inspector.ResponseHeaders.Any(header => header is { Name: "X-Origin", Value: "loopback" })).IsTrue();
            await Assert.That(inspector.ResponseRaw).Contains(LoopbackOrigin.SampleBody.TrimEnd());

            var filter = DesktopTests.Find<TextBox>(window, "FilterBox");
            filter.Text = "no-such-capture";
            await Assert.That(captures.Sessions.Count).IsEqualTo(0);
            filter.Text = "sample";
            await Assert.That(captures.Sessions.Count).IsEqualTo(1);
            filter.Text = string.Empty;

            var sampleUrl = TestCapture.SampleUrl(captures.SamplePort!.Value).AbsoluteUri;
            DesktopTests.Click(window, "TestCaptureButton");
            await WaitUntilAsync(
                () => captures.Sessions.Any(item => item.Url == sampleUrl && item.Capture.State == CaptureState.Completed),
                cancellationToken);
            var selected = captures.Sessions.Single(item => item.Url == sampleUrl);
            list.SelectedItem = selected;
            var inspectorTabs = DesktopTests.Find<TabControl>(window, "Inspector");
            inspectorTabs.SelectedItem = DesktopTests.Find<TabItem>(inspectorTabs, "InspectorJsonTab");
            window.UpdateLayout();
            var responseJson = DesktopTests.Find<TextBox>(inspectorTabs, "ResponseJson");
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                window.RequestedThemeVariant = theme;
                window.UpdateLayout();

                await Assert.That(window.ActualThemeVariant).IsEqualTo(theme);
                await Assert.That(responseJson.IsEffectivelyVisible).IsTrue();
                using var payload = JsonDocument.Parse(responseJson.Text!);
                await Assert.That(payload.RootElement.GetProperty("message").GetString()).IsEqualTo("Overture test capture");
            }

            DesktopTests.Click(window, "InspectionSettingsButton");
            var workspace = DesktopTests.Find<TabControl>(window, "WorkspaceTabs");
            var settingsTab = DesktopTests.Find<TabItem>(workspace, "SettingsTab");
            await WaitUntilAsync(() => ReferenceEquals(workspace.SelectedItem, settingsTab), cancellationToken);
            workspace.SelectedItem = DesktopTests.Find<TabItem>(workspace, "CaptureTab");
            window.UpdateLayout();
            await Assert.That(ReferenceEquals(list.SelectedItem, selected)).IsTrue();
            await Assert.That(inspectorTabs.SelectedItem).IsEqualTo(DesktopTests.Find<TabItem>(inspectorTabs, "InspectorJsonTab"));
            await Assert.That(responseJson.IsEffectivelyVisible).IsTrue();

            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.UpdateLayout();
            var compactPanes = DesktopTests.Find<TabStrip>(window, "CompactPaneSelector");
            await WaitUntilAsync(() => compactPanes.IsEffectivelyVisible && !responseJson.IsEffectivelyVisible, cancellationToken);
            await Assert.That(list.IsEffectivelyVisible).IsTrue();
            compactPanes.SelectedIndex = 1;
            window.UpdateLayout();
            await WaitUntilAsync(() => responseJson.IsEffectivelyVisible && !list.IsEffectivelyVisible, cancellationToken);
            var inspectorPane = DesktopTests.Find<Control>(window, "CaptureInspectorPane");
            await Assert.That(inspectorPane.Bounds.Width).IsGreaterThan(window.ClientSize.Width / 2);
            window.Width = 1200;
            window.Height = 760;
            window.UpdateLayout();
            await WaitUntilAsync(() => !compactPanes.IsEffectivelyVisible && list.IsEffectivelyVisible, cancellationToken);

            var idsBeforePause = captures.Sessions.Select(item => item.Capture.Id).ToHashSet();
            DesktopTests.Click(window, "RecordingButton");
            await WaitUntilAsync(() => !captures.IsRecording, cancellationToken);
            var pausedTarget = origin.Http("/while-paused");
            await Assert.That(await client.GetStringAsync(pausedTarget, cancellationToken)).IsEqualTo("ok");

            DesktopTests.Click(window, "RecordingButton");
            await WaitUntilAsync(() => captures.IsRecording, cancellationToken);
            DesktopTests.Click(window, "TestCaptureButton");
            await WaitUntilAsync(
                () => captures.Sessions.Any(item => item.Url == sampleUrl &&
                    !idsBeforePause.Contains(item.Capture.Id) && item.Capture.State == CaptureState.Completed),
                cancellationToken);
            await Assert.That(captures.Sessions.Any(item => item.Url == pausedTarget.AbsoluteUri)).IsFalse();
            await Assert.That(captures.Sessions.Count).IsEqualTo(idsBeforePause.Count + 1);

            var xmlTarget = origin.Http("/echo-xml");
            byte[] xmlBody = [.. "<root><item>sample</item></root>"u8, 0x00, 0xFF];
            using var xmlContent = new ByteArrayContent(xmlBody);
            xmlContent.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
            using var xmlResponse = await client.PostAsync(xmlTarget, xmlContent, cancellationToken);
            await Assert.That((await xmlResponse.Content.ReadAsByteArrayAsync(cancellationToken)).SequenceEqual(xmlBody)).IsTrue();

            await WaitUntilAsync(
                () => captures.Sessions.Any(item => item.Url == xmlTarget.AbsoluteUri && item.Capture.State == CaptureState.Completed),
                cancellationToken);
            list.SelectedItem = captures.Sessions.Single(item => item.Url == xmlTarget.AbsoluteUri);
            inspectorTabs.SelectedItem = DesktopTests.Find<TabItem>(inspectorTabs, "InspectorXmlTab");
            window.UpdateLayout();

            foreach (var name in new[] { "RequestXmlPreview", "ResponseXmlPreview" })
            {
                var pane = DesktopTests.Find<Control>(inspectorTabs, name);
                await Assert.That(pane.IsEffectivelyVisible).IsTrue();
                var formatted = DesktopTests.Find<TextBox>(pane, "FormattedXml");
                var trailing = DesktopTests.Find<TextBox>(pane, "TrailingXmlData");
                await Assert.That(formatted.Text).Contains("<item>sample</item>");
                await Assert.That(trailing.Text).StartsWith("00000020  00 FF");
                await Assert.That(trailing.Text).EndsWith("|..|");
                await Assert.That(formatted.IsReadOnly && trailing.IsReadOnly).IsTrue();
            }

            await Assert.That(captures.Inspector!.RequestRaw).Contains("00 FF");
            await Assert.That(captures.Inspector!.ResponseRaw).Contains("00 FF");

            inspectorTabs.SelectedItem = DesktopTests.Find<TabItem>(inspectorTabs, "InspectorHexTab");
            window.UpdateLayout();
            foreach (var name in new[] { "RequestHexPreview", "ResponseHexPreview" })
            {
                var pane = DesktopTests.Find<Control>(inspectorTabs, name);
                var dump = DesktopTests.Find<TextBox>(pane, "BodyHexDump");
                await Assert.That(dump.IsEffectivelyVisible && dump.IsReadOnly).IsTrue();
                await Assert.That(dump.Text).StartsWith("00000000  3C 72 6F 6F 74 3E");
                await Assert.That(dump.Text).Contains("|<root><i");
                await Assert.That(dump.Text).Contains("00000020  00 FF");
                await Assert.That(dump.Text).EndsWith("|..|");
            }
        }
        finally
        {
            window.Close();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(6), CancellationToken.None);
        }

        return true;
    }

}
