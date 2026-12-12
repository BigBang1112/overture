using Overture.Contracts.Captures;
using Overture.Desktop.Inspector;
using Overture.Desktop.Sharing;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class CaptureTextTests
{
    private static readonly string[] Secrets =
    [
        "hunter2", "t0k3n", "s3ss10n", "c00k1e", "pa55w0rd", "r3fr3sh", "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.c2ln"
    ];

    [Test]
    public async Task RawRequest_WithBody_WritesStartLineHeadersAndBody()
    {
        // Arrange
        var capture = Capture() with { RequestHeaders = [new("Content-Type", "text/plain")] };
        var body = new DecodedBody("hello", "text/plain", null);

        // Act
        var raw = CaptureText.RawRequest(capture, body);

        // Assert
        await Assert.That(raw).IsEqualTo("POST https://example.com/login HTTP/1.1\nContent-Type: text/plain\n\nhello");
    }

    [Test]
    public async Task Summary_CaptureWithSecretsEverywhere_LeavesOutEverySecretValueTheRedactorReplaces()
    {
        // Arrange
        var capture = Capture() with
        {
            Url = "https://ann:hunter2@example.com/login?access_token=t0k3n&page=1",
            RequestHeaders = [new("Cookie", "sid=s3ss10n"), new("Content-Type", "application/json")],
            ResponseHeaders = [new("Set-Cookie", "id=c00k1e; Path=/"), new("Content-Type", "application/json")]
        };
        var request = new DecodedBody("""{"user":"ann","password":"pa55w0rd"}""", "application/json", null);
        var response = new DecodedBody(
            """{"refresh_token":"r3fr3sh","note":"eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.c2ln"}""", "application/json", null);

        // Act
        var redacted = Redactor.BuiltIn.Redact(capture, request, response);
        var summary = CaptureText.Summary(capture, redacted);

        // Assert
        foreach (var secret in Secrets)
        {
            await Assert.That(summary).DoesNotContain(secret);
        }

        await Assert.That(summary).StartsWith(
            "POST https://[redacted]@example.com/login?access_token=[redacted]&page=1\nStatus: 200 OK · 12 ms\n");
        await Assert.That(summary).Contains("\"user\": \"ann\"");
        await Assert.That(redacted.Report.Describe()).IsEqualTo(
            "URL: user name and password, access_token\n" +
            "Request headers: Cookie\n" +
            "Request body: password\n" +
            "Response headers: Set-Cookie\n" +
            "Response body: refresh_token, JSON Web Token");
    }

    [Test]
    public async Task Summary_BodyWithBackticksAndBinaryResponse_FencesSafelyAndSaysWhatIsLeftOut()
    {
        // Arrange
        var capture = Capture() with { ResponseHeaders = [new("Content-Type", "image/png")] };
        var request = new DecodedBody("```code```", "text/markdown", null);
        var response = new DecodedBody(null, "image/png", "The body is binary (image/png, 3 KB).");

        // Act
        var summary = CaptureText.Summary(capture, Redactor.BuiltIn.Redact(capture, request, response));

        // Assert
        await Assert.That(summary).IsEqualTo(
            "POST https://example.com/login\n" +
            "Status: 200 OK · 12 ms\n" +
            "\n````http\nPOST https://example.com/login HTTP/1.1\n\n```code```\n````\n" +
            "\n```http\nHTTP/1.1 200 OK\nContent-Type: image/png\n```\n" +
            "Response body not included. The body is binary (image/png, 3 KB).\n");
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
