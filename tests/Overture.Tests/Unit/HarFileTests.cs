using System.Text;
using System.Text.Json;
using Overture.Contracts.Captures;
using Overture.Desktop.Inspector;
using Overture.Desktop.Sharing;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class HarFileTests
{
    [Test]
    public async Task WriteAsync_CaptureWithSecrets_WritesHarWithRedactedValuesInEveryField()
    {
        // Arrange
        var capture = Capture() with
        {
            Url = "https://example.com/login?access_token=t0k3n&q=a+b%21",
            RequestHeaders =
            [
                new("Authorization", "Bearer hunter2"),
                new("Cookie", "sid=s3ss10n; theme=dark"),
                new("Content-Type", "application/json")
            ],
            ResponseHeaders =
            [
                new("Set-Cookie", "id=c00k1e; Path=/; HttpOnly; Secure"),
                new("Location", "/next?code=c0d3"),
                new("Content-Type", "application/json; charset=utf-8")
            ],
            RequestBody = new CapturedBody(36, IsComplete: true),
            ResponseBody = new CapturedBody(26, IsComplete: true)
        };
        var request = new DecodedBody("""{"user":"ann","password":"pa55w0rd"}""", "application/json", null);
        var response = new DecodedBody("""{"refresh_token":"r3fr3sh"}""", "application/json", null);

        // Act
        var (text, har) = await WriteAsync((capture, request, response));

        // Assert
        foreach (var secret in new[] { "t0k3n", "hunter2", "s3ss10n", "c00k1e", "c0d3", "pa55w0rd", "r3fr3sh" })
        {
            await Assert.That(text).DoesNotContain(secret);
        }

        using var document = JsonDocument.Parse(text);
        var log = document.RootElement.GetProperty("log");
        await Assert.That(log.GetProperty("version").GetString()).IsEqualTo("1.2");
        await Assert.That(log.GetProperty("creator").GetProperty("name").GetString()).IsEqualTo("Overture");
        var entry = log.GetProperty("entries").EnumerateArray().Single();
        await Assert.That(entry.GetProperty("startedDateTime").GetString()).IsEqualTo("1970-01-01T00:00:00.0000000+00:00");

        var harRequest = entry.GetProperty("request");
        await Assert.That(harRequest.GetProperty("method").GetString()).IsEqualTo("POST");
        await Assert.That(harRequest.GetProperty("url").GetString())
            .IsEqualTo("https://example.com/login?access_token=[redacted]&q=a+b%21");
        await Assert.That(Pairs(harRequest, "queryString")).IsEquivalentTo(["access_token=[redacted]", "q=a b!"]);
        await Assert.That(Pairs(harRequest, "cookies")).IsEquivalentTo(["sid=[redacted]", "theme=[redacted]"]);
        await Assert.That(Pairs(harRequest, "headers")).Contains("Authorization=Bearer [redacted]");
        var postData = harRequest.GetProperty("postData");
        await Assert.That(postData.GetProperty("mimeType").GetString()).IsEqualTo("application/json");
        await Assert.That(postData.GetProperty("text").GetString()).Contains("\"password\": \"[redacted]\"");
        await Assert.That(harRequest.GetProperty("bodySize").GetInt64()).IsEqualTo(36);

        var harResponse = entry.GetProperty("response");
        await Assert.That(harResponse.GetProperty("status").GetInt32()).IsEqualTo(200);
        await Assert.That(harResponse.GetProperty("statusText").GetString()).IsEqualTo("OK");
        var cookie = harResponse.GetProperty("cookies").EnumerateArray().Single();
        await Assert.That(cookie.GetProperty("value").GetString()).IsEqualTo("[redacted]");
        await Assert.That(cookie.GetProperty("path").GetString()).IsEqualTo("/");
        await Assert.That(cookie.GetProperty("httpOnly").GetBoolean()).IsTrue();
        await Assert.That(harResponse.GetProperty("redirectURL").GetString()).IsEqualTo("/next?code=[redacted]");
        var content = harResponse.GetProperty("content");
        await Assert.That(content.GetProperty("mimeType").GetString()).IsEqualTo("application/json; charset=utf-8");
        await Assert.That(content.GetProperty("text").GetString()).Contains("\"refresh_token\": \"[redacted]\"");
        await Assert.That(content.GetProperty("size").GetInt64())
            .IsEqualTo(Encoding.UTF8.GetByteCount(content.GetProperty("text").GetString()!));
        await Assert.That(entry.TryGetProperty("comment", out _)).IsFalse();
        await Assert.That(har.BodiesLeftOut).IsEqualTo(0);
    }

    [Test]
    public async Task WriteAsync_NewConnection_SplitsTheTimesTheHarWay()
    {
        // Arrange
        var capture = Capture() with
        {
            Timings = new CaptureTimings
            {
                ConnectMilliseconds = 10,
                TlsHandshakeMilliseconds = 20,
                TimeToFirstByteMilliseconds = 100.12345,
                DownloadMilliseconds = 5,
                TotalMilliseconds = 106
            }
        };

        // Act
        var (text, _) = await WriteAsync((capture, DecodedBody.None, DecodedBody.None));

        // Assert
        using var document = JsonDocument.Parse(text);
        var entry = document.RootElement.GetProperty("log").GetProperty("entries")[0];
        var timings = entry.GetProperty("timings");
        await Assert.That(timings.GetProperty("connect").GetDouble()).IsEqualTo(30);
        await Assert.That(timings.GetProperty("ssl").GetDouble()).IsEqualTo(20);
        await Assert.That(timings.GetProperty("dns").GetDouble()).IsEqualTo(-1);
        await Assert.That(timings.GetProperty("wait").GetDouble()).IsEqualTo(70.123);
        await Assert.That(timings.GetProperty("receive").GetDouble()).IsEqualTo(5);
        await Assert.That(entry.GetProperty("time").GetDouble()).IsEqualTo(105.123);
    }

    [Test]
    public async Task WriteAsync_FailedRequestWithoutResponse_WritesStatusZeroAndTheRedactedFailure()
    {
        // Arrange
        var capture = Capture() with
        {
            State = CaptureState.Failed,
            StatusCode = null,
            Failure = "The server closed the connection after Bearer abcdefgh12345678 was sent.",
            Timings = new CaptureTimings { ConnectionReused = true, TotalMilliseconds = 40 }
        };

        // Act
        var (text, _) = await WriteAsync((capture, DecodedBody.None, DecodedBody.None));

        // Assert
        using var document = JsonDocument.Parse(text);
        var entry = document.RootElement.GetProperty("log").GetProperty("entries")[0];
        var response = entry.GetProperty("response");
        await Assert.That(response.GetProperty("status").GetInt32()).IsEqualTo(0);
        await Assert.That(response.GetProperty("statusText").GetString()).IsEqualTo(string.Empty);
        await Assert.That(response.GetProperty("bodySize").GetInt64()).IsEqualTo(-1);
        await Assert.That(entry.GetProperty("comment").GetString())
            .IsEqualTo("The server closed the connection after Bearer [redacted] was sent.");
        await Assert.That(entry.GetProperty("timings").GetProperty("connect").GetDouble()).IsEqualTo(-1);
        await Assert.That(entry.GetProperty("timings").GetProperty("wait").GetDouble()).IsEqualTo(40);
        await Assert.That(entry.GetProperty("request").TryGetProperty("postData", out _)).IsFalse();
    }

    [Test]
    public async Task WriteAsync_BinaryResponse_LeavesTheBodyOutAndSaysWhy()
    {
        // Arrange
        var capture = Capture() with
        {
            ResponseHeaders = [new("Content-Type", "image/png")],
            ResponseBody = new CapturedBody(3000, IsComplete: true)
        };
        var response = new DecodedBody(null, "image/png", "The body is binary (image/png, 2.9 KB).");

        // Act
        var (text, har) = await WriteAsync((capture, DecodedBody.None, response));

        // Assert
        using var document = JsonDocument.Parse(text);
        var content = document.RootElement.GetProperty("log").GetProperty("entries")[0]
            .GetProperty("response").GetProperty("content");
        await Assert.That(content.TryGetProperty("text", out _)).IsFalse();
        await Assert.That(content.GetProperty("size").GetInt64()).IsEqualTo(3000);
        await Assert.That(content.GetProperty("comment").GetString())
            .IsEqualTo("Left out: The body is binary (image/png, 2.9 KB).");
        await Assert.That(har.BodiesLeftOut).IsEqualTo(1);
    }

    [Test]
    public async Task PrepareAsync_TunnelAndTwoRequests_LeavesOutTheTunnelAndReportsAcrossRequestsOldestFirst()
    {
        // Arrange
        CapturedHeader[] headers = [new("Authorization", "Bearer hunter2")];
        CapturedExchange[] captures =
        [
            Capture() with { Id = 2, StartedAt = DateTimeOffset.UnixEpoch.AddSeconds(2), RequestHeaders = headers },
            Capture() with { Id = 3, Kind = CaptureKind.Tunnel, Method = "CONNECT", Url = "example.com:443" },
            Capture() with { Id = 1, RequestHeaders = headers }
        ];

        // Act
        var har = await HarFile.PrepareAsync(captures, Redactor.BuiltIn, CancellationToken.None);

        // Assert
        await Assert.That(string.Join(',', har.Entries.Select(entry => entry.Capture.Id))).IsEqualTo("1,2");
        await Assert.That(har.TunnelsLeftOut).IsEqualTo(1);
        await Assert.That(har.Report.Describe()).IsEqualTo("Request headers: Authorization (2 values)");
    }

    private static async Task<(string Text, HarFile Har)> WriteAsync(
        params (CapturedExchange Capture, DecodedBody Request, DecodedBody Response)[] captures)
    {
        var report = new RedactionReport();
        var entries = captures
            .Select(capture => (capture.Capture, Redactor.BuiltIn.Redact(
                capture.Capture, capture.Request, capture.Response, int.MaxValue, report)))
            .ToArray();
        var har = new HarFile(entries, report, tunnelsLeftOut: 0);
        using var stream = new MemoryStream();
        await har.WriteAsync(stream, CancellationToken.None);
        return (Encoding.UTF8.GetString(stream.ToArray()), har);
    }

    private static string[] Pairs(JsonElement element, string name)
    {
        return element.GetProperty(name).EnumerateArray()
            .Select(pair => $"{pair.GetProperty("name").GetString()}={pair.GetProperty("value").GetString()}")
            .ToArray();
    }

    private static CapturedExchange Capture()
    {
        return new CapturedExchange
        {
            Id = 1,
            Kind = CaptureKind.Http,
            State = CaptureState.Completed,
            StartedAt = DateTimeOffset.UnixEpoch,
            Method = "POST",
            Url = "https://example.com/login",
            StatusCode = 200,
            Timings = new CaptureTimings { TotalMilliseconds = 12 }
        };
    }
}
