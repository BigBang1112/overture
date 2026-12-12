using Overture.Contracts.Captures;
using Overture.Desktop.Inspector;
using Overture.Desktop.Sharing;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class CurlCommandTests
{
    [Test]
    public async Task Build_PostWithBody_WritesHeadersAndDataAndLeavesOutConnectionHeaders()
    {
        // Arrange
        var capture = Capture("POST", "https://api.example.com/items?q=a b",
        [
            new("Host", "api.example.com"),
            new("Content-Type", "application/json"),
            new("Content-Length", "13"),
            new("Accept-Encoding", "gzip, br"),
            new("X-Empty", string.Empty),
            new("Proxy-Connection", "keep-alive")
        ]);
        var body = new DecodedBody("{\"it's\":true}", "application/json", null);

        // Act
        var command = CurlCommand.Build(capture, body);

        // Assert
        await Assert.That(command).IsEqualTo(
            "curl 'https://api.example.com/items?q=a b' \\\n" +
            "  -H 'Content-Type: application/json' \\\n" +
            "  -H 'X-Empty;' \\\n" +
            "  --compressed \\\n" +
            "  --data-raw '{\"it'\\''s\":true}'");
    }

    [Test]
    [Arguments("GET", false, "curl https://example.com/")]
    [Arguments("HEAD", false, "curl https://example.com/ \\\n  --head")]
    [Arguments("DELETE", false, "curl https://example.com/ \\\n  -X DELETE")]
    [Arguments("PUT", true, "curl https://example.com/ \\\n  -X PUT \\\n  --data-raw x")]
    [Arguments("POST", true, "curl https://example.com/ \\\n  --data-raw x")]
    public async Task Build_Method_AddsAFlagOnlyWhenCurlWouldUseAnother(string method, bool hasBody, string expected)
    {
        // Arrange
        var capture = Capture(method, "https://example.com/", []);
        var body = hasBody ? new DecodedBody("x", "text/plain", null) : DecodedBody.None;

        // Act
        var command = CurlCommand.Build(capture, body);

        // Assert
        await Assert.That(command).IsEqualTo(expected);
    }

    private static CapturedExchange Capture(string method, string url, IReadOnlyList<CapturedHeader> headers)
    {
        return new CapturedExchange
        {
            Id = 1,
            Kind = CaptureKind.Http,
            State = CaptureState.Completed,
            StartedAt = DateTimeOffset.UnixEpoch,
            Method = method,
            Url = url,
            RequestHeaders = headers
        };
    }
}
