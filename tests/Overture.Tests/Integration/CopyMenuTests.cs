using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Overture.Contracts.Captures;
using Overture.Desktop.Capture;
using Overture.Desktop.Sharing;
using Overture.Desktop.Views;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

[IntegrationTest]
[NotInParallel(DesktopTests.Key)]
public sealed class CopyMenuTests
{
    private const string BearerToken = "s3cr3t-b34r3r-t0k3n";
    private const string Password = "pa55w0rd";
    private const string QueryToken = "qu3ry-t0k3n";

    [Test]
    public async Task CopyMenuCopiesTheRequestAsCurlAndAReviewedRedactedSummary(CancellationToken cancellationToken)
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
        window.Show();
        try
        {
            await WaitUntilAsync(() => model.Proxy.ProxyAddress is not null, cancellationToken);
            using (var handler = new SocketsHttpHandler { Proxy = new WebProxy(new Uri(model.Proxy.ProxyAddress!), BypassOnLocal: false) })
            using (var client = new HttpClient(handler, disposeHandler: false))
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, origin.Http($"/echo?access_token={QueryToken}&page=2"));
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", BearerToken);
                request.Content = new StringContent($$"""{"user":"ann","password":"{{Password}}"}""", Encoding.UTF8, "application/json");
                using var response = await client.SendAsync(request, cancellationToken);
                response.EnsureSuccessStatusCode();
            }

            await WaitUntilAsync(() => captures.Requests.Any(item => item.Capture.State == CaptureState.Completed), cancellationToken);
            DesktopTests.Find<ListBox>(window, "RequestList").SelectedItem = captures.Requests.Single();
            window.UpdateLayout();

            // The Copy button's menu copies the request as curl, credentials and all.
            DesktopTests.Click(window, "CopyCaptureButton");
            var menu = (MenuFlyout)DesktopTests.Find<Button>(window, "CopyCaptureButton").Flyout!;
            var items = menu.Items.OfType<MenuItem>().ToDictionary(item => (string)item.Header!);
            await Assert.That(items.Values.All(item => item.Command is not null && item.IsEffectivelyEnabled)).IsTrue();
            items["Copy as cURL"].Command!.Execute(null);
            menu.Hide();
            var clipboard = window.Clipboard!;
            await WaitUntilAsync(() => model.Notice?.StartsWith("Copied the request as a curl command", StringComparison.Ordinal) == true, cancellationToken);
            var curl = await clipboard.TryGetTextAsync();
            await Assert.That(curl).StartsWith($"curl '{origin.Http("/echo")}?access_token={QueryToken}&page=2'");
            await Assert.That(curl).Contains($"-H 'Authorization: Bearer {BearerToken}'");
            await Assert.That(curl).Contains($$"""--data-raw '{"user":"ann","password":"{{Password}}"}'""");

            // The redacted summary is shown for review first, and copied as it is in the preview.
            DesktopTests.Click(window, "CopyCaptureButton");
            items["Copy redacted summary…"].Command!.Execute(null);
            menu.Hide();
            await WaitUntilAsync(() => window.OwnedWindows.OfType<RedactedSummaryDialog>().Any(), cancellationToken);
            var dialog = window.OwnedWindows.OfType<RedactedSummaryDialog>().Single();
            var summary = DesktopTests.Find<TextBox>(dialog, "SummaryBox").Text!;
            await Assert.That(summary).DoesNotContain(BearerToken).And.DoesNotContain(Password).And.DoesNotContain(QueryToken);
            await Assert.That(summary).Contains("Authorization: Bearer [redacted]").And.Contains("\"password\": \"[redacted]\"");
            await Assert.That(DesktopTests.Find<SelectableTextBlock>(dialog, "ReportText").Text)
                .IsEqualTo("URL: access_token\nRequest headers: Authorization\nRequest body: password\nResponse body: password");
            DesktopTests.Click(dialog, "CopySummaryButton");
            await WaitUntilAsync(() => model.Notice == "Copied the redacted summary.", cancellationToken);
            await Assert.That(await clipboard.TryGetTextAsync()).IsEqualTo(summary);

            // The request list's context menu offers the same commands.
            var listMenu = (MenuFlyout)DesktopTests.Find<ListBox>(window, "RequestList").ContextFlyout!;
            var listItems = listMenu.Items.OfType<MenuItem>().Select(item => (string)item.Header!).ToArray();
            await Assert.That(items.Keys.All(listItems.Contains)).IsTrue();
        }
        finally
        {
            window.Close();
        }

        await closed.Task.WaitAsync(cancellationToken);
        return true;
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
