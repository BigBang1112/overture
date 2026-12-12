using System.ComponentModel;
using System.Net;
using Avalonia.Controls.Presenters;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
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
        var window = new MainWindow();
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

            var target = origin.Http("/sample" + LoopbackOrigin.SampleQuery);
            using (var handler = new SocketsHttpHandler { Proxy = new WebProxy(proxyAddress, BypassOnLocal: false) })
            using (var client = new HttpClient(handler, disposeHandler: false))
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
            list.SelectedIndex = 0;
            var inspector = captures.Inspector ?? throw new InvalidOperationException("Selecting a row did not open the inspector.");
            await Assert.That(inspector.Fields[0].Value).IsEqualTo("201 Created (completed)");
            await Assert.That(inspector.ResponseHeaders.Any(header => header is { Name: "X-Origin", Value: "loopback" })).IsTrue();
            await Assert.That(inspector.ResponseRaw).Contains(LoopbackOrigin.SampleBody.TrimEnd());
            await Assert.That(inspector.ResponseJson).Contains("no JSON body");

            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                window.RequestedThemeVariant = theme;
                window.UpdateLayout();

                var row = list.ContainerFromIndex(0)
                    ?? throw new InvalidOperationException("The capture row was not rendered.");
                var presenter = row.GetVisualDescendants().OfType<ContentPresenter>().First();
                var cells = presenter.GetVisualDescendants().OfType<TextBlock>()
                    .Select(block => block.Text ?? string.Empty)
                    .ToArray();

                await Assert.That(window.ActualThemeVariant).IsEqualTo(theme);
                await Assert.That(presenter.BorderBrush is ISolidColorBrush { Color.A: > 0 }).IsTrue();
                await Assert.That(cells.Take(3)).IsEquivalentTo(new[] { "GET", target.AbsoluteUri, "201" });
            }

            captures.FilterText = "no-such-capture";
            await Assert.That(captures.Sessions.Count).IsEqualTo(0);
            await Assert.That(captures.EmptyText).StartsWith("No captures match");
            captures.FilterText = "sample";
            await Assert.That(captures.Sessions.Count).IsEqualTo(1);
            captures.FilterText = string.Empty;

            // Test capture goes through the proxy to its built-in sample server and shows formatted JSON.
            await window.TestCaptureAsync();
            await Assert.That(captures.Notice).StartsWith("Test capture succeeded");
            await WaitUntilAsync(
                () => captures.Sessions.Any(item => item.Url.EndsWith("/overture-test", StringComparison.Ordinal) &&
                    item.Capture.State == CaptureState.Completed),
                cancellationToken);
            captures.SelectedSession = captures.Sessions.First(item => item.Url.EndsWith("/overture-test", StringComparison.Ordinal));
            await Assert.That(captures.Inspector!.ResponseJson).Contains("\"message\": \"Overture test capture\"");

            // Pausing stops recording, not forwarding.
            var countBeforePause = captures.Sessions.Count;
            await window.SetRecordingAsync(false);
            await WaitUntilAsync(() => !captures.IsRecording, cancellationToken);
            await window.TestCaptureAsync();
            await Assert.That(captures.Notice).Contains("recording is paused");
            await Assert.That(captures.Sessions.Count).IsEqualTo(countBeforePause);
            await window.SetRecordingAsync(true);
            await WaitUntilAsync(() => captures.IsRecording, cancellationToken);
        }
        finally
        {
            window.Close();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(6), CancellationToken.None);
        }

        return true;
    }
}
