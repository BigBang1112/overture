using System.Net;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Overture.Contracts.Captures;
using Overture.Contracts.Ipc.Commands;
using Overture.Desktop.Capture;
using Overture.Desktop.Resend;
using Overture.Desktop.Views;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

[IntegrationTest]
[NotInParallel(DesktopTests.Key)]
public sealed class ResendDialogTests
{
    [Test]
    public async Task AnEditedRequestIsResentCapturedWhilePausedAndSelected(CancellationToken cancellationToken)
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
            using (var content = new StringContent("{\"name\":\"original\"}", Encoding.UTF8, "application/json"))
            using (var response = await client.PostAsync(origin.Http("/echo"), content, cancellationToken))
            {
                response.EnsureSuccessStatusCode();
            }

            await WaitUntilAsync(() => captures.Requests.Any(item => item.Capture.State == CaptureState.Completed), cancellationToken);
            await window.Connection.SendAsync(new SetRecording(false), CancellationToken.None);
            await WaitUntilAsync(() => !model.Proxy.IsRecording, cancellationToken);
            DesktopTests.Find<ListBox>(window, "RequestList").SelectedItem = captures.Requests.Single();
            window.UpdateLayout();

            DesktopTests.Click(window, "ResendCaptureButton");
            await WaitUntilAsync(() => window.OwnedWindows.OfType<ResendDialog>().Any(), cancellationToken);
            var dialog = window.OwnedWindows.OfType<ResendDialog>().Single();
            await Assert.That(DesktopTests.Find<TextBox>(dialog, "MethodBox").Text).IsEqualTo("POST");
            await Assert.That(DesktopTests.Find<TextBox>(dialog, "UrlBox").Text).IsEqualTo(origin.Http("/echo").AbsoluteUri);
            var headers = DesktopTests.Find<TextBox>(dialog, "HeadersBox");
            await Assert.That(headers.Text).Contains("Content-Type: application/json");
            await Assert.That(headers.Text).DoesNotContain("Host:");
            var body = DesktopTests.Find<TextBox>(dialog, "BodyBox");
            await Assert.That(body.Text).IsEqualTo("{\"name\":\"original\"}");

            // A bad header line keeps the dialog open and says what is wrong.
            headers.Text += "\nnot a header";
            DesktopTests.Click(dialog, "SendButton");
            await Assert.That(DesktopTests.Find<TextBlock>(dialog, "ErrorText").Text).StartsWith("Header line");
            await Assert.That(window.OwnedWindows.Contains(dialog)).IsTrue();

            headers.Text = "Content-Type: application/json";
            DesktopTests.Find<TextBox>(dialog, "MethodBox").Text = "PATCH";
            body.Text = "{\"name\":\"edited\"}";
            DesktopTests.Click(dialog, "SendButton");

            // Recording is paused, yet the resent request is captured and selected.
            await WaitUntilAsync(() => captures.SelectedRequest?.Capture is { ResendId: not null, State: CaptureState.Completed }, cancellationToken);
            var resent = captures.SelectedRequest!.Capture;
            await Assert.That(resent.Method).IsEqualTo("PATCH");
            await Assert.That(resent.StatusCode).IsEqualTo(200);
            await Assert.That(captures.Requests.Count).IsEqualTo(2);
            var echoed = await CapturedBodies.TextAsync(resent.ResponseBody!);
            await Assert.That(echoed).Contains("\"method\":\"PATCH\"").And.Contains("edited");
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
