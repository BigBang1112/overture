using System.Text;
using Overture.Contracts.Captures;
using Overture.Contracts.Ipc.Commands;
using Overture.Proxy.Http;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class RequestResenderTests
{
    [Test]
    public async Task TryWriteHead_HttpPost_UsesAbsoluteFormAndSetsManagedHeaders()
    {
        // Arrange
        var command = new ResendRequest(1, "POST", "http://example.com:8080/items?q=1#top",
            [new("Accept", "*/*"), new("host", "other.example"), new("Transfer-Encoding", "chunked"), new("Connection", "keep-alive")],
            BodyFile: null);

        // Act
        var failure = RequestResender.TryWriteHead(command, 0, out var address, out var head);

        // Assert
        await Assert.That(failure).IsNull();
        await Assert.That(address.AbsoluteUri).IsEqualTo("http://example.com:8080/items?q=1#top");
        await Assert.That(Encoding.UTF8.GetString(head)).IsEqualTo(
            "POST http://example.com:8080/items?q=1 HTTP/1.1\r\n" +
            "Host: example.com:8080\r\n" +
            "Accept: */*\r\n" +
            "Content-Length: 0\r\n" +
            "Connection: close\r\n\r\n");
    }

    [Test]
    public async Task TryWriteHead_HttpsGet_UsesOriginFormWithoutContentLength()
    {
        // Arrange
        var command = new ResendRequest(1, "GET", "https://bücher.example/a%20b", [new("X-Name", "Ünï")], BodyFile: null);

        // Act
        var failure = RequestResender.TryWriteHead(command, 0, out _, out var head);

        // Assert
        await Assert.That(failure).IsNull();
        await Assert.That(Encoding.UTF8.GetString(head)).IsEqualTo(
            "GET /a%20b HTTP/1.1\r\n" +
            "Host: xn--bcher-kva.example\r\n" +
            "X-Name: Ünï\r\n" +
            "Connection: close\r\n\r\n");
    }

    [Test]
    [Arguments("GET", "https://example.com/", "Bad Name", "value", "header name")]
    [Arguments("GET", "https://example.com/", "X-Split", "a\r\nInjected: yes", "control character")]
    [Arguments("CONNECT", "https://example.com/", "X-A", "1", "CONNECT")]
    [Arguments("G T", "https://example.com/", "X-A", "1", "method")]
    [Arguments("GET", "file:///etc/hosts", "X-A", "1", "URL")]
    [Arguments("GET", "https://user:secret@example.com/", "X-A", "1", "user name")]
    public async Task TryWriteHead_InvalidRequest_ExplainsWhy(
        string method, string url, string headerName, string headerValue, string mentioned)
    {
        // Arrange
        var command = new ResendRequest(1, method, url, [new CapturedHeader(headerName, headerValue)], BodyFile: null);

        // Act
        var failure = RequestResender.TryWriteHead(command, 0, out _, out var head);

        // Assert
        await Assert.That(failure).Contains(mentioned);
        await Assert.That(head).IsEmpty();
    }

    [Test]
    public async Task TryWriteHead_HeadersOverTheLimit_IsRejected()
    {
        // Arrange
        var command = new ResendRequest(1, "GET", "https://example.com/",
            [new("X-Large", new string('a', HttpWireHead.MaxHeadBytes))], BodyFile: null);

        // Act
        var failure = RequestResender.TryWriteHead(command, 0, out _, out _);

        // Assert
        await Assert.That(failure).Contains("KB");
    }
}
