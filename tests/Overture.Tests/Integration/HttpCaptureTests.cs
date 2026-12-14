using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Styling;
using AvaloniaHex.Rendering;
using Overture.Contracts.Captures;
using Overture.Desktop.Capture;
using Overture.Desktop.Inspector;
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
        var window = new MainWindow(DesktopTests.Data, new FakeCertificateTrust());
        var model = window.Model;
        var captures = model.Captures;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.TrySetResult();
        window.Show();

        try
        {
            window.UpdateLayout();
            var toolbar = DesktopTests.Find<Grid>(window, "ToolbarLayout");
            var recordingButton = DesktopTests.Find<Button>(window, "RecordingButton");
            var inspectionButton = DesktopTests.Find<Button>(window, "InspectionSettingsButton");
            var toolbarHeightBeforeListening = toolbar.Bounds.Height;
            var recordingPositionBeforeListening = recordingButton.TranslatePoint(default, window);
            var inspectionPositionBeforeListening = inspectionButton.TranslatePoint(default, window);

            await WaitUntilAsync(() => model.Proxy.ProxyAddress is not null || model.Proxy.ListeningText.StartsWith("Stopped", StringComparison.Ordinal), cancellationToken);
            var proxyAddress = new Uri(model.Proxy.ProxyAddress ?? throw new InvalidOperationException(model.Proxy.ListeningText));
            await WaitUntilAsync(() => model.Inspection.ShowSetupOffer, cancellationToken);
            window.UpdateLayout();
            await Assert.That(toolbar.Bounds.Height).IsEqualTo(toolbarHeightBeforeListening);
            await Assert.That(recordingButton.TranslatePoint(default, window)).IsEqualTo(recordingPositionBeforeListening);
            await Assert.That(inspectionButton.TranslatePoint(default, window)).IsEqualTo(inspectionPositionBeforeListening);
            await Assert.That(model.Proxy.IsRecording).IsTrue();
            await Assert.That(model.Inspection.StatusText).StartsWith("Off");
            var summary = DesktopTests.Find<TextBlock>(window, "RequestSummary");
            await Assert.That(summary.IsEffectivelyVisible).IsTrue();
            await Assert.That(summary.Text).IsEqualTo("0 requests");
            var copyAddress = DesktopTests.Find<Button>(window, "CopyProxyAddressButton");
            await Assert.That(recordingButton.TranslatePoint(default, window)!.Value.X)
                .IsGreaterThan(copyAddress.TranslatePoint(default, window)!.Value.X + copyAddress.Bounds.Width);
            var endpoint = $"127.0.0.1:{proxyAddress.Port}";
            await Assert.That(DesktopTests.Find<SelectableTextBlock>(window, "ProxyEndpointLabel").Text).IsEqualTo(endpoint);
            DesktopTests.Click(window, "CopyProxyAddressButton");
            var proxyUrl = $"http://{endpoint}";
            await WaitUntilAsync(() => model.Notice == $"Copied {proxyUrl}.", cancellationToken);
            await Assert.That(await window.Clipboard!.TryGetTextAsync()).IsEqualTo(proxyUrl);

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

            await WaitUntilAsync(() => captures.Requests.Any(item => item.Capture.State == CaptureState.Completed), cancellationToken);

            var list = DesktopTests.Find<ListBox>(window, "RequestList");
            var requestRow = captures.Requests.Single(item => item.Url == target.AbsoluteUri);
            list.SelectedItem = requestRow;
            var inspector = captures.Inspector ?? throw new InvalidOperationException("Selecting a row did not open the inspector.");
            await WaitUntilAsync(() => inspector.Loading.IsCompleted, cancellationToken);
            await Assert.That(inspector.ResponseHeaders.Any(header => header is { Name: "X-Origin", Value: "loopback" })).IsTrue();

            // The Query tab lists the URL's parameters, decoded.
            var tabs = DesktopTests.Find<TabControl>(window, "Inspector");
            var queryTab = DesktopTests.Find<TabItem>(window, "InspectorQueryTab");
            await Assert.That(queryTab.IsVisible).IsTrue();
            tabs.SelectedItem = queryTab;
            window.UpdateLayout();
            var queryList = DesktopTests.Find<ItemsControl>(window, "QueryParameterList");
            await Assert.That(queryList.ItemCount).IsEqualTo(1);
            await Assert.That(inspector.QueryParameters.Single()).IsEqualTo(new QueryParameter("source", "test/client"));

            // Right-clicking a header copies it, or just its value.
            tabs.SelectedItem = DesktopTests.Find<TabItem>(window, "InspectorHeadersTab");
            window.UpdateLayout();
            var headerList = DesktopTests.Find<ItemsControl>(window, "ResponseHeaderList");
            var originIndex = inspector.ResponseHeaders.ToList().FindIndex(header => header.Name == "X-Origin");
            var headerRow = (Border)((ContentPresenter)headerList.ContainerFromIndex(originIndex)!).Child!;
            var headerMenu = headerRow.ContextMenu!;
            headerMenu.Open(headerRow);
            foreach (var (item, expected) in new[] { ("Copy header", "X-Origin: loopback"), ("Copy value", "loopback") })
            {
                headerMenu.Items.OfType<MenuItem>().Single(menuItem => (string?)menuItem.Header == item)
                    .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                while (await window.Clipboard!.TryGetTextAsync() != expected)
                {
                    await Task.Delay(20, cancellationToken);
                }
            }

            headerMenu.Close();

            // The raw request is shorter than the response, so it takes only the height it needs.
            var rawLayout = DesktopTests.Find<Grid>(window, "RawLayout");
            await Assert.That(rawLayout.RowDefinitions[1].Height.IsAuto).IsTrue();
            await Assert.That(rawLayout.RowDefinitions[3].Height.IsStar).IsTrue();
            await Assert.That(inspector.ResponseRaw).Contains(LoopbackOrigin.SampleBody.TrimEnd());
            if (OperatingSystem.IsWindows())
            {
                using var inspectorProcess = Process.GetCurrentProcess();
                await Assert.That(inspector.Fields).Contains(new InspectorField("Process", inspectorProcess.ProcessName));
            }
            else
            {
                // Only Windows reports the client process, so the field would always say Unknown.
                await Assert.That(inspector.Fields.Any(field => field.Label == "Process")).IsFalse();
            }

            await Assert.That(inspector.Fields.Single(field => field.Label == "Started").StartsGroup).IsTrue();

            var filter = DesktopTests.Find<TextBox>(window, "FilterBox");
            filter.Text = "no-such-capture";
            await Assert.That(captures.Requests.Count).IsEqualTo(0);
            await Assert.That(summary.Text).StartsWith("0 of 1 requests");
            filter.Text = "sample";
            await Assert.That(captures.Requests.Count).IsEqualTo(1);
            if (OperatingSystem.IsWindows())
            {
                using var process = Process.GetCurrentProcess();
                await Assert.That(requestRow.Capture.ClientProcess).IsEqualTo(new CapturedClientProcess(process.Id, process.ProcessName));
                filter.Text = FormattableString.Invariant($"process:{process.Id}");
            }
            else
            {
                await Assert.That(requestRow.ProcessText).IsEqualTo("Unknown");
                filter.Text = "process:unknown";
            }

            await Assert.That(captures.Requests.Single()).IsEqualTo(requestRow);
            filter.Text = string.Empty;

            var workspace = DesktopTests.Find<TabControl>(window, "WorkspaceTabs");
            var settingsTab = DesktopTests.Find<TabItem>(workspace, "SettingsTab");
            var captureTab = DesktopTests.Find<TabItem>(workspace, "CaptureTab");
            void RunTestCapture()
            {
                workspace.SelectedItem = settingsTab;
                window.UpdateLayout();
                DesktopTests.Click(settingsTab, "TestCaptureButton");
                workspace.SelectedItem = captureTab;
                window.UpdateLayout();
            }

            var sampleUrl = TestCapture.SampleUrl(model.Proxy.SamplePort!.Value).AbsoluteUri;
            RunTestCapture();
            await WaitUntilAsync(
                () => captures.Requests.Any(item => item.Url == sampleUrl && item.Capture.State == CaptureState.Completed),
                cancellationToken);
            var selected = captures.Requests.Single(item => item.Url == sampleUrl);
            list.SelectedItem = selected;
            await WaitUntilAsync(() => captures.InspectorReady.IsCompleted, cancellationToken);
            var inspectorTabs = DesktopTests.Find<TabControl>(window, "Inspector");

            // A URL without a query string has no Query tab.
            await Assert.That(DesktopTests.Find<TabItem>(inspectorTabs, "InspectorQueryTab").IsVisible).IsFalse();
            var bodyTab = DesktopTests.Find<TabItem>(inspectorTabs, "InspectorBodyTab");
            inspectorTabs.SelectedItem = bodyTab;
            window.UpdateLayout();
            await Assert.That(captures.Inspector!.ResponseBody.Kind).IsEqualTo(BodyViewKind.Json);
            var responseJson = DesktopTests.Find<PayloadEditor>(DesktopTests.Find<Control>(inspectorTabs, "ResponseBodyPane"), "BodyText");
            await Assert.That(responseJson.HighlightedScope).IsEqualTo("source.json");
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
            await WaitUntilAsync(() => ReferenceEquals(workspace.SelectedItem, settingsTab), cancellationToken);
            await Assert.That(summary.IsEffectivelyVisible).IsTrue();
            workspace.SelectedItem = captureTab;
            window.UpdateLayout();
            await Assert.That(ReferenceEquals(list.SelectedItem, selected)).IsTrue();
            await Assert.That((inspectorTabs.SelectedItem as TabItem)?.Name).IsEqualTo("InspectorBodyTab");
            await Assert.That(responseJson.IsEffectivelyVisible).IsTrue();

            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.UpdateLayout();
            var compactPanes = DesktopTests.Find<TabStrip>(window, "CompactPaneSelector");
            await WaitUntilAsync(() => compactPanes.IsEffectivelyVisible && !responseJson.IsEffectivelyVisible, cancellationToken);
            await Assert.That(list.IsEffectivelyVisible).IsTrue();
            var compactCopyPosition = copyAddress.TranslatePoint(default, window)!.Value;
            var compactRecordingPosition = recordingButton.TranslatePoint(default, window)!.Value;
            await Assert.That(compactRecordingPosition.Y).IsEqualTo(compactCopyPosition.Y);
            await Assert.That(compactRecordingPosition.X).IsGreaterThan(compactCopyPosition.X + copyAddress.Bounds.Width);
            await Assert.That(toolbar.Bounds.Height).IsEqualTo(toolbarHeightBeforeListening);
            // Enter opens the selected request in the inspector; the find key goes back to the filter.
            list.ContainerFromItem(selected)!.Focus();
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            window.UpdateLayout();
            await WaitUntilAsync(() => responseJson.IsEffectivelyVisible && !list.IsEffectivelyVisible, cancellationToken);
            await Assert.That(compactPanes.SelectedIndex).IsEqualTo(1);
            var inspectorPane = DesktopTests.Find<Control>(window, "CaptureInspectorPane");
            await Assert.That(inspectorPane.Bounds.Width).IsGreaterThan(window.ClientSize.Width / 2);

            inspectorTabs.SelectedItem = DesktopTests.Find<TabItem>(inspectorTabs, "InspectorRawTab");
            window.UpdateLayout();
            var rawViewport = DesktopTests.Find<ScrollViewer>(inspectorTabs, "RawViewport");
            var rawResponse = DesktopTests.Find<PayloadEditor>(rawViewport, "ResponseRaw");
            await Assert.That(rawViewport.Extent.Height).IsGreaterThan(rawViewport.Viewport.Height);
            rawViewport.ScrollToEnd();
            window.UpdateLayout();
            await Assert.That(rawResponse.TranslatePoint(default, rawViewport)!.Value.Y).IsLessThan(rawViewport.Viewport.Height);
            inspectorTabs.SelectedItem = bodyTab;
            window.UpdateLayout();

            window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.Control);
            window.UpdateLayout();
            await WaitUntilAsync(() => list.IsEffectivelyVisible && filter.IsFocused, cancellationToken);
            compactPanes.SelectedIndex = 1;
            window.UpdateLayout();
            window.Width = 1200;
            window.Height = 760;
            window.UpdateLayout();
            await WaitUntilAsync(() => !compactPanes.IsEffectivelyVisible && list.IsEffectivelyVisible, cancellationToken);

            var idsBeforePause = captures.Requests.Select(item => item.Capture.Id).ToHashSet();
            DesktopTests.Click(window, "RecordingButton");
            await WaitUntilAsync(() => !model.Proxy.IsRecording, cancellationToken);
            var pausedTarget = origin.Http("/while-paused");
            await Assert.That(await client.GetStringAsync(pausedTarget, cancellationToken)).IsEqualTo("ok");

            DesktopTests.Click(window, "RecordingButton");
            await WaitUntilAsync(() => model.Proxy.IsRecording, cancellationToken);
            RunTestCapture();
            await WaitUntilAsync(
                () => captures.Requests.Any(item => item.Url == sampleUrl &&
                    !idsBeforePause.Contains(item.Capture.Id) && item.Capture.State == CaptureState.Completed),
                cancellationToken);
            await Assert.That(captures.Requests.Any(item => item.Url == pausedTarget.AbsoluteUri)).IsFalse();
            await Assert.That(captures.Requests.Count).IsEqualTo(idsBeforePause.Count + 1);

            var xmlTarget = origin.Http("/echo-xml");
            byte[] xmlBody = [.. "<root><item>sample</item></root>"u8, 0x00, 0xFF];
            using var xmlContent = new ByteArrayContent(xmlBody);
            xmlContent.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
            using var xmlResponse = await client.PostAsync(xmlTarget, xmlContent, cancellationToken);
            await Assert.That((await xmlResponse.Content.ReadAsByteArrayAsync(cancellationToken)).SequenceEqual(xmlBody)).IsTrue();

            await WaitUntilAsync(
                () => captures.Requests.Any(item => item.Url == xmlTarget.AbsoluteUri && item.Capture.State == CaptureState.Completed),
                cancellationToken);
            var xmlRow = captures.Requests.Single(item => item.Url == xmlTarget.AbsoluteUri);
            list.SelectedItem = xmlRow;
            await WaitUntilAsync(() => captures.InspectorReady.IsCompleted, cancellationToken);
            window.UpdateLayout();
            await Assert.That((inspectorTabs.SelectedItem as TabItem)?.Name).IsEqualTo("InspectorBodyTab");

            foreach (var name in new[] { "RequestBodyPane", "ResponseBodyPane" })
            {
                var pane = DesktopTests.Find<Control>(DesktopTests.Find<Control>(inspectorTabs, name), "BodyXml");
                await Assert.That(pane.IsEffectivelyVisible).IsTrue();
                var formatted = DesktopTests.Find<PayloadEditor>(pane, "FormattedXml");
                await Assert.That(formatted.HighlightedScope).IsEqualTo("text.xml");

                // A splitter between the XML and its trailing data resizes both.
                var splitter = DesktopTests.Find<GridSplitter>(pane, "TrailingXmlSplitter");
                await Assert.That(splitter.IsEffectivelyVisible).IsTrue();
                var heightBefore = formatted.Bounds.Height;
                splitter.RaiseEvent(new VectorEventArgs { RoutedEvent = Thumb.DragStartedEvent, Vector = default });
                splitter.RaiseEvent(new VectorEventArgs { RoutedEvent = Thumb.DragDeltaEvent, Vector = new Vector(0, -20) });
                splitter.RaiseEvent(new VectorEventArgs { RoutedEvent = Thumb.DragCompletedEvent, Vector = default });
                window.UpdateLayout();
                await Assert.That(formatted.Bounds.Height).IsEqualTo(heightBefore - 20).Within(1);
                var trailing = DesktopTests.Find<CaptureHexEditor>(pane, "TrailingXmlHexEditor");
                await Assert.That(formatted.Text).Contains("<item>sample</item>");
                await Assert.That(((BodyView)DesktopTests.Find<Control>(inspectorTabs, name).DataContext!).Note)
                    .IsEqualTo("Data after the XML is shown below in hex.");
                await Assert.That(formatted.IsReadOnly).IsTrue();
                await Assert.That(trailing.StartOffset).IsEqualTo(32);
                await VerifyHexEditorAsync(trailing, xmlBody[32..]);
                trailing.Caret.PrimaryColumnIndex = 1;
                trailing.Selection.SelectAll();
                await trailing.Copy();
                await Assert.That(await window.Clipboard!.TryGetTextAsync()).IsEqualTo("00 FF");
            }

            // Raw shows the trailing bytes as they came, decoded like the rest of the body.
            await Assert.That(captures.Inspector!.RequestRaw).EndsWith("\n\n<root><item>sample</item></root>\0\uFFFD");
            await Assert.That(captures.Inspector!.ResponseRaw).EndsWith("\n\n<root><item>sample</item></root>\0\uFFFD");

            inspectorTabs.SelectedItem = DesktopTests.Find<TabItem>(inspectorTabs, "InspectorHexTab");
            window.UpdateLayout();
            foreach (var paneName in new[] { "RequestHexPreview", "ResponseHexPreview" })
            {
                var pane = DesktopTests.Find<Control>(inspectorTabs, paneName);
                var editor = DesktopTests.Find<CaptureHexEditor>(pane, "BodyHexEditor");
                await Assert.That(editor.IsEffectivelyVisible).IsTrue();
                await VerifyHexEditorAsync(editor, xmlBody);
            }

            inspectorTabs.SelectedItem = bodyTab;

            // HEAD can carry a request body, but Content-Length on its response describes the GET representation.
            var headTarget = origin.Http("/fixed?head");
            using (var head = new HttpRequestMessage(HttpMethod.Head, headTarget))
            using (var response = await client.SendAsync(head, cancellationToken))
            {
                await Assert.That(response.Content.Headers.ContentLength ?? 0).IsGreaterThan(0);
                await Assert.That(await response.Content.ReadAsStringAsync(cancellationToken)).IsEmpty();
            }

            await WaitUntilAsync(
                () => captures.Requests.Any(item => item.Url == headTarget.AbsoluteUri && item.Capture.State == CaptureState.Completed),
                cancellationToken);
            list.SelectedItem = captures.Requests.Single(item => item.Url == headTarget.AbsoluteUri);
            window.UpdateLayout();
            await Assert.That(bodyTab.IsVisible).IsFalse();
            await Assert.That(DesktopTests.Find<TabItem>(inspectorTabs, "InspectorHexTab").IsVisible).IsFalse();
            await Assert.That(DesktopTests.Find<TabItem>(inspectorTabs, "InspectorRawTab").IsVisible).IsTrue();
            await Assert.That((inspectorTabs.SelectedItem as TabItem)?.Name).IsEqualTo("InspectorOverviewTab");

            var headUpload = origin.Http("/digest?head-upload");
            using (var head = new HttpRequestMessage(HttpMethod.Head, headUpload) { Content = new StringContent("HEAD body") })
            using (var response = await client.SendAsync(head, cancellationToken))
            {
                await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
            }

            await WaitUntilAsync(
                () => captures.Requests.Any(item => item.Url == headUpload.AbsoluteUri && item.Capture.State == CaptureState.Completed),
                cancellationToken);
            list.SelectedItem = captures.Requests.Single(item => item.Url == headUpload.AbsoluteUri);
            await captures.InspectorReady.WaitAsync(cancellationToken);
            window.UpdateLayout();
            await Assert.That(bodyTab.IsVisible).IsTrue();
            await Assert.That((inspectorTabs.SelectedItem as TabItem)?.Name).IsEqualTo("InspectorBodyTab");
            await Assert.That(captures.Inspector!.RequestRaw).Contains("HEAD body");

            // A tunnel has only Overview and Headers; the Body tab comes back with the next HTTP request.
            var closedPort = DesktopTests.FreePort();
            using (var connect = await RawHttp.ConnectAsync(proxyAddress.Port, cancellationToken))
            {
                await connect.SendAsync($"CONNECT 127.0.0.1:{closedPort} HTTP/1.1\r\nHost: 127.0.0.1:{closedPort}\r\n\r\n", cancellationToken);
                await Assert.That(await connect.ReadHeadAsync(cancellationToken)).StartsWith("HTTP/1.1 502 ");
            }

            await WaitUntilAsync(
                () => captures.Requests.Any(item => item.Capture.Kind == CaptureKind.Tunnel && item.Capture.State == CaptureState.Failed),
                cancellationToken);
            list.SelectedItem = captures.Requests.Single(item => item.Capture.Kind == CaptureKind.Tunnel);
            window.UpdateLayout();
            await Assert.That((inspectorTabs.SelectedItem as TabItem)?.Name).IsEqualTo("InspectorOverviewTab");
            foreach (var hidden in new[] { "InspectorBodyTab", "InspectorRawTab", "InspectorRulesTab", "InspectorHexTab" })
            {
                await Assert.That(DesktopTests.Find<TabItem>(inspectorTabs, hidden).IsVisible).IsFalse();
            }

            list.SelectedItem = xmlRow;
            window.UpdateLayout();
            await Assert.That((inspectorTabs.SelectedItem as TabItem)?.Name).IsEqualTo("InspectorBodyTab");
            await Assert.That(bodyTab.IsVisible).IsTrue();
        }
        finally
        {
            window.Close();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(6), CancellationToken.None);
        }

        return true;
    }

    private static async Task VerifyHexEditorAsync(CaptureHexEditor editor, byte[] expected)
    {
        await Assert.That(editor.IsEffectivelyVisible).IsTrue();
        var document = editor.Document ?? throw new InvalidOperationException("The hex editor has no document.");
        await Assert.That(document.IsReadOnly).IsTrue();
        await Assert.That(document.Length).IsEqualTo((ulong)expected.Length);
        var bytes = new byte[expected.Length];
        document.ReadBytes(0, bytes);
        await Assert.That(bytes.SequenceEqual(expected)).IsTrue();
        await Assert.That(editor.Columns[0] is OffsetColumn && editor.Columns[1] is HexColumn &&
            editor.Columns[2] is AsciiColumn).IsTrue();
        await Assert.That(editor.HexView.VisualLines.Count).IsGreaterThan(0);
    }

}
