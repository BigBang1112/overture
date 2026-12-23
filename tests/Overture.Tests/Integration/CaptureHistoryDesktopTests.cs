using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Overture.Contracts.Captures;
using Overture.Desktop.Views;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

[IntegrationTest]
[NotInParallel(DesktopTests.Key)]
public sealed class CaptureHistoryDesktopTests
{
    [Test]
    public Task KeptCapturesComeBackAfterARestartUntilTheUserOptsOut(CancellationToken cancellationToken)
    {
        return RunAsync(VerifyAsync, cancellationToken);
    }

    [Test]
    public Task DownloadsCutOffByClosingKeepWhatArrived(CancellationToken cancellationToken)
    {
        return RunAsync(VerifyCutOffDownloadAsync, cancellationToken);
    }

    private static async Task RunAsync(Func<CancellationToken, Task<bool>> verify, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(40));
        DesktopTests.UseFreshSettings();
        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        try
        {
            await session.Dispatch(() => verify(timeout.Token), timeout.Token);
        }
        finally
        {
            await Task.Run(session.Dispose, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task<bool> VerifyAsync(CancellationToken cancellationToken)
    {
        // The user opts in and captures a request.
        var (first, firstClosed) = Open();
        await DesktopTests.WaitUntilListeningAsync(first, cancellationToken);
        await Assert.That(first.Model.History.KeepCaptures).IsFalse();
        SetKeepCaptures(first, true);
        await CaptureAsync(first, 1, cancellationToken);
        var url = first.Model.Captures.Requests[0].Capture.Url;
        first.Close();
        await firstClosed.WaitAsync(cancellationToken);

        // The next run shows it with its body, and lists new requests after it.
        var (second, secondClosed) = Open();
        await DesktopTests.WaitUntilListeningAsync(second, cancellationToken);
        var requests = second.Model.Captures.Requests;
        await Assert.That(requests.Count).IsEqualTo(1);
        await Assert.That(requests[0].Capture.Url).IsEqualTo(url);
        var body = await CapturedBodies.BytesAsync(requests[0].Capture.ResponseBody!);
        await Assert.That(body.Length).IsGreaterThan(0);
        await CaptureAsync(second, 2, cancellationToken);
        await Assert.That(requests[1].Capture.Id).IsGreaterThan(requests[0].Capture.Id);

        // Opting out deletes both when the desktop closes.
        SetKeepCaptures(second, false);
        second.Close();
        await secondClosed.WaitAsync(cancellationToken);
        await Assert.That(Directory.EnumerateFileSystemEntries(DesktopTests.Data.Captures)).IsEmpty();
        return true;
    }

    private static async Task<bool> VerifyCutOffDownloadAsync(CancellationToken cancellationToken)
    {
        // The desktop closes while a response is still streaming.
        await using var origin = await LoopbackOrigin.StartAsync(cancellationToken);
        var (first, firstClosed) = Open();
        var address = await DesktopTests.WaitUntilListeningAsync(first, cancellationToken);
        SetKeepCaptures(first, true);
        using var client = TestClients.Create(new Uri(address));
        using var response = await client.GetAsync(origin.Http("/stream"), HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        await stream.ReadExactlyAsync(new byte[LoopbackOrigin.StreamedChunk.Length], cancellationToken);
        first.Close();
        await firstClosed.WaitAsync(cancellationToken);

        // The next run still has the part that arrived.
        var (second, secondClosed) = Open();
        await DesktopTests.WaitUntilListeningAsync(second, cancellationToken);
        var capture = second.Model.Captures.Requests.Single().Capture;
        await Assert.That(capture.Failure).IsEqualTo(CapturedExchange.ProxyStoppedFailure);
        await Assert.That(capture.ResponseBody!.IsInterrupted).IsTrue();
        await Assert.That(await CapturedBodies.TextAsync(capture.ResponseBody)).IsEqualTo(LoopbackOrigin.StreamedChunk);
        second.Close();
        await secondClosed.WaitAsync(cancellationToken);
        return true;
    }

    private static async Task CaptureAsync(MainWindow window, int count, CancellationToken cancellationToken)
    {
        await window.ProxyActions.TestCaptureAsync();
        var requests = window.Model.Captures.Requests;
        while (requests.Count != count || requests.Any(request => request.Capture.State == CaptureState.InProgress))
        {
            await Task.Delay(20, cancellationToken);
        }
    }

    private static void SetKeepCaptures(MainWindow window, bool keep)
    {
        var tabs = DesktopTests.Find<TabControl>(window, "WorkspaceTabs");
        tabs.SelectedItem = DesktopTests.Find<TabItem>(window, "SettingsTab");
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        DesktopTests.Find<CheckBox>(window, "KeepCapturesBox").IsChecked = keep;
    }

    private static (MainWindow Window, Task Closed) Open()
    {
        var window = new MainWindow(DesktopTests.Data, new FakeCertificateTrust());
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.TrySetResult();
        window.Show();
        return (window, closed.Task);
    }
}
