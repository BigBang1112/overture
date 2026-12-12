using System.Net;

namespace Overture.Desktop.Capture;

/// <summary>Sends one request through the proxy to its built-in sample server.</summary>
internal static class TestCapture
{
    public static Uri SampleUrl(int samplePort)
    {
        return new UriBuilder(Uri.UriSchemeHttp, "127.0.0.1", samplePort, "/overture-test").Uri;
    }

    public static async Task<string> SendAsync(
        Uri proxyAddress, int samplePort, bool isRecording, ILogger logger, CancellationToken cancellationToken)
    {
        using var handler = new SocketsHttpHandler
        {
            // Loopback targets bypass proxies unless told otherwise.
            Proxy = new WebProxy(proxyAddress, BypassOnLocal: false),
            UseProxy = true,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(5)
        };
        using var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(10)
        };

        try
        {
            using var response = await client.GetAsync(SampleUrl(samplePort), cancellationToken);
            var status = (int)response.StatusCode;
            return isRecording
                ? $"Test capture succeeded: the sample server answered {status} through the proxy. Select it in the list to inspect it."
                : $"The sample server answered {status} through the proxy, but recording is paused, so it was not captured.";
        }
        catch (Exception exception) when (exception is HttpRequestException ||
            (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            DesktopLog.TestCaptureFailed(logger, exception.GetType().FullName);
            return "Test capture failed: the request did not reach the sample server through the proxy. See the log folder for details.";
        }
    }
}
