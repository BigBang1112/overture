using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Overture.Contracts.Captures;
using Overture.Desktop.Capture;
using Overture.Desktop.Sharing;
using Overture.Desktop.Views;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

[IntegrationTest]
[NotInParallel(DesktopTests.Key)]
public sealed class HarExportTests
{
    private const string BearerToken = "s3cr3t-b34r3r-t0k3n";
    private const string Password = "pa55w0rd";

    [Test]
    public async Task ExportAsHarSavesTheSelectedRequestsRedactedAfterTheUserReviewsThem(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        DesktopTests.UseFreshSettings();

        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        try
        {
            await session.Dispatch(() => VerifyAsync(origin, timeout.Token), timeout.Token);
        }
        finally
        {
            await Task.Run(session.Dispose, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task<bool> VerifyAsync(LoopbackOrigin origin, CancellationToken cancellationToken)
    {
        var window = new MainWindow(DesktopTests.Data, new FakeCertificateTrust());
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.TrySetResult();
        var model = window.Model;
        var captures = model.Captures;
        var saved = new MemoryStream();
        var picks = 0;
        window.CaptureActions.PickHarFile = _ =>
        {
            picks++;
            return Task.FromResult<(Stream, string)?>(picks == 1 ? null : (saved, "traffic.har"));
        };
        window.Show();
        try
        {
            await WaitUntilAsync(() => model.Proxy.ProxyAddress is not null, cancellationToken);
            using (var handler = new SocketsHttpHandler { Proxy = new WebProxy(new Uri(model.Proxy.ProxyAddress!), BypassOnLocal: false) })
            using (var client = new HttpClient(handler, disposeHandler: false))
            {
                for (var page = 1; page <= 2; page++)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, origin.Http($"/echo?page={page}"));
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", BearerToken);
                    request.Content = new StringContent($$"""{"user":"ann","password":"{{Password}}"}""", Encoding.UTF8, "application/json");
                    using var response = await client.SendAsync(request, cancellationToken);
                    response.EnsureSuccessStatusCode();
                }
            }

            await WaitUntilAsync(() => captures.Requests.Count(item => item.Capture.State == CaptureState.Completed) == 2, cancellationToken);
            var list = DesktopTests.Find<ListBox>(window, "RequestList");
            list.SelectAll();
            window.UpdateLayout();
            var menu = (MenuFlyout)list.ContextFlyout!;
            menu.ShowAt(list);
            var export = menu.Items.OfType<MenuItem>().Single(item => (string)item.Header! == "Export as HAR…");
            await Assert.That(export.IsEffectivelyEnabled).IsTrue();
            var exportHar = export.Command!;
            menu.Hide();

            // Cancelling the review saves nothing.
            exportHar.Execute(null);
            var dialog = await DialogAsync(window, cancellationToken);
            await Assert.That(DesktopTests.Find<TextBlock>(dialog, "ContentsText").Text).StartsWith("2 requests will be saved");
            await Assert.That(DesktopTests.Find<SelectableTextBlock>(dialog, "ReportText").Text).IsEqualTo(
                "Request headers: Authorization (2 values)\nRequest body: password (2 values)\nResponse body: password (2 values)");
            await Assert.That(DesktopTests.Find<TextBlock>(dialog, "LeftOutText").IsVisible).IsFalse();
            DesktopTests.Click(dialog, "CancelHarButton");
            await WaitUntilAsync(() => !window.OwnedWindows.OfType<HarExportDialog>().Any(), cancellationToken);
            await Assert.That(picks).IsEqualTo(0);

            // Cancelling the file dialog saves nothing either.
            exportHar.Execute(null);
            DesktopTests.Click(await DialogAsync(window, cancellationToken), "SaveHarButton");
            await WaitUntilAsync(() => picks == 1, cancellationToken);

            // Saving writes both requests, redacted, oldest first.
            exportHar.Execute(null);
            DesktopTests.Click(await DialogAsync(window, cancellationToken), "SaveHarButton");
            await WaitUntilAsync(() => model.Notice == "Saved 2 requests to traffic.har.", cancellationToken);
            var text = Encoding.UTF8.GetString(saved.ToArray());
            await Assert.That(text).DoesNotContain(BearerToken).And.DoesNotContain(Password);
            using var document = JsonDocument.Parse(text);
            var entries = document.RootElement.GetProperty("log").GetProperty("entries").EnumerateArray().ToArray();
            await Assert.That(string.Join(' ', entries.Select(entry => entry.GetProperty("request").GetProperty("url").GetString())))
                .IsEqualTo($"{origin.Http("/echo?page=1")} {origin.Http("/echo?page=2")}");
            await Assert.That(entries[0].GetProperty("response").GetProperty("content").GetProperty("text").GetString())
                .Contains("\\\"password\\\":\\\"[redacted]\\\"");
        }
        finally
        {
            window.Close();
        }

        await closed.Task.WaitAsync(cancellationToken);
        return true;
    }

    private static async Task<HarExportDialog> DialogAsync(MainWindow window, CancellationToken cancellationToken)
    {
        await WaitUntilAsync(() => window.OwnedWindows.OfType<HarExportDialog>().Any(), cancellationToken);
        return window.OwnedWindows.OfType<HarExportDialog>().Single();
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken cancellationToken)
    {
        while (!condition())
        {
            await Task.Delay(20, cancellationToken);
        }

        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background, cancellationToken);
    }
}
