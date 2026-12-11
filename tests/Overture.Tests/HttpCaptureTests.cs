using System.Collections.Specialized;
using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Overture.Desktop;
using Overture.Desktop.Views;

namespace Overture.Tests;

public sealed class HttpCaptureTests
{
    [Test]
    public async Task GetReachesOriginAndAppearsInDesktop(CancellationToken cancellationToken)
    {
        const string expectedBody = "Overture loopback test\n";
        const string expectedQuery = "?source=test%2Fclient";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using var origin = builder.Build();
        origin.Run(context =>
        {
            if (context.Request.Path != "/sample" ||
                context.Request.QueryString.Value != expectedQuery ||
                context.Request.Headers["X-Request"] != "capture-test" ||
                context.Request.Headers.ContainsKey("X-Hop"))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return Task.CompletedTask;
            }

            context.Response.StatusCode = StatusCodes.Status201Created;
            context.Response.Headers["X-Origin"] = "loopback";
            return context.Response.WriteAsync(expectedBody, context.RequestAborted);
        });
        await origin.StartAsync(timeout.Token);
        var target = new Uri(new Uri(origin.Urls.Single()), "/sample" + expectedQuery);

        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        try
        {
            await session.Dispatch(() => VerifyDesktopCaptureAsync(target, expectedBody, timeout.Token), timeout.Token);
        }
        finally
        {
            // Dispatch can resume on the UI thread, which Dispose waits to exit.
            await Task.Run(session.Dispose, CancellationToken.None).ConfigureAwait(false);
        }

    }

    private static async Task<bool> VerifyDesktopCaptureAsync(
        Uri target, string expectedBody, CancellationToken cancellationToken)
    {
        var window = new MainWindow();
        var captures = (CaptureViewModel)window.DataContext!;
        var listening = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
        var captured = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        captures.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(CaptureViewModel.ProxyAddress))
            {
                if (captures.ProxyAddress is { } address)
                {
                    listening.TrySetResult(new Uri(address));
                }
                else
                {
                    listening.TrySetException(new InvalidOperationException(captures.Status));
                }
            }
        };
        ((INotifyCollectionChanged)captures.Sessions).CollectionChanged += (_, _) => captured.TrySetResult();
        window.Closed += (_, _) => closed.TrySetResult();
        window.Show();

        try
        {
            var proxyAddress = await listening.Task.WaitAsync(cancellationToken);
            using var handler = new SocketsHttpHandler
            {
                Proxy = new WebProxy(proxyAddress, BypassOnLocal: false)
            };
            using var client = new HttpClient(handler, disposeHandler: false);
            using var request = new HttpRequestMessage(HttpMethod.Get, target);
            request.Headers.Add("X-Request", "capture-test");
            request.Headers.Connection.Add("X-Hop");
            request.Headers.Add("X-Hop", "do not forward");

            using var response = await client.SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);
            await Assert.That(response.Headers.GetValues("X-Origin").Single()).IsEqualTo("loopback");
            await Assert.That(body).IsEqualTo(expectedBody);
            await captured.Task.WaitAsync(cancellationToken);

            var list = window.FindControl<ListBox>("SessionList")!;
            list.SelectedIndex = 0;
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
                await Assert.That(cells).IsEquivalentTo(new[] { "GET", target.AbsoluteUri, "201" });
            }
        }
        finally
        {
            window.Close();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(6), CancellationToken.None);
        }

        return true;
    }

    private static class HeadlessApp
    {
        public static AppBuilder BuildAvaloniaApp()
        {
            return AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
        }
    }
}
