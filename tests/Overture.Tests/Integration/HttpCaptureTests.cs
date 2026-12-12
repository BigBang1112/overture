using System.Net;
using System.Text.Json;
using Avalonia.Controls;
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

            var list = window.FindControl<ListBox>("SessionList")!;
            list.SelectedItem = captures.Sessions.Single(item => item.Url == target.AbsoluteUri);
            var inspector = captures.Inspector ?? throw new InvalidOperationException("Selecting a row did not open the inspector.");
            await Assert.That(inspector.ResponseHeaders.Any(header => header is { Name: "X-Origin", Value: "loopback" })).IsTrue();
            await Assert.That(inspector.ResponseRaw).Contains(LoopbackOrigin.SampleBody.TrimEnd());

            var filter = window.FindControl<TextBox>("FilterBox")!;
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
            list.SelectedItem = captures.Sessions.Single(item => item.Url == sampleUrl);
            var inspectorTabs = window.FindControl<TabControl>("Inspector")!;
            inspectorTabs.SelectedItem = window.FindControl<TabItem>("InspectorJsonTab");
            var responseJson = window.FindControl<TextBox>("ResponseJson")!;
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                window.RequestedThemeVariant = theme;
                window.UpdateLayout();

                await Assert.That(window.ActualThemeVariant).IsEqualTo(theme);
                await Assert.That(responseJson.IsEffectivelyVisible).IsTrue();
                using var payload = JsonDocument.Parse(responseJson.Text!);
                await Assert.That(payload.RootElement.GetProperty("message").GetString()).IsEqualTo("Overture test capture");
            }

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
        }
        finally
        {
            window.Close();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(6), CancellationToken.None);
        }

        return true;
    }
}
