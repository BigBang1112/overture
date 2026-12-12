using System.Text;
using Overture.Contracts.Captures;
using Overture.Contracts.Rules;
using Overture.Proxy.Http;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class HttpWireHeadEditTests
{
    private const string Head = "GET / HTTP/1.1\r\nHost: example.test\r\nX-Name: one\r\nAccept: */*\r\nX-Name: two\r\n\r\n";

    [Test]
    public async Task WithEdits_SetRepeatedField_ReplacesAllWhereTheFirstWas(CancellationToken cancellationToken)
    {
        // Arrange
        var head = await ReadAsync(Head, cancellationToken);

        // Act
        var edited = head.WithEdits([new HeaderEdit(HeaderEditKind.Set, "x-name", "three")]);

        // Assert
        await Assert.That(edited.CaptureHeaders()).IsEquivalentTo(new[]
        {
            new CapturedHeader("Host", "example.test"),
            new CapturedHeader("x-name", "three"),
            new CapturedHeader("Accept", "*/*")
        });
    }

    [Test]
    public async Task WithEdits_AddThenRemove_AppliesInOrder(CancellationToken cancellationToken)
    {
        // Arrange
        var head = await ReadAsync(Head, cancellationToken);

        // Act
        var edited = head.WithEdits(
        [
            new HeaderEdit(HeaderEditKind.Add, "X-Rule", "ü"),
            new HeaderEdit(HeaderEditKind.Remove, "X-Name", null)
        ]);

        // Assert
        await Assert.That(edited.CaptureHeaders()).IsEquivalentTo(new[]
        {
            new CapturedHeader("Host", "example.test"),
            new CapturedHeader("Accept", "*/*"),
            new CapturedHeader("X-Rule", "ü")
        });
    }

    [Test]
    [Arguments("POST / HTTP/1.1\r\nContent-Length: 3\r\nX-After: 1\r\n\r\n")]
    [Arguments("GET / HTTP/1.1\r\nX-After: 1\r\n\r\n")]
    public async Task WithEdits_ReplacementBodyLength_SetsSingleContentLength(string text, CancellationToken cancellationToken)
    {
        // Arrange
        var head = await ReadAsync(text, cancellationToken);

        // Act
        var edited = head.WithEdits([], contentLength: 12);

        // Assert
        await Assert.That(edited.ContentLength).IsEqualTo(12);
        await Assert.That(edited.Values("Content-Length").Single()).IsEqualTo("12");
        await Assert.That(edited.Values("X-After").Single()).IsEqualTo("1");
    }

    [Test]
    public async Task WithEdits_ReplacementBodyOfChunkedMessage_Throws(CancellationToken cancellationToken)
    {
        // Arrange
        var head = await ReadAsync("POST / HTTP/1.1\r\nTransfer-Encoding: chunked\r\n\r\n", cancellationToken);

        // Act
        var edit = () => head.WithEdits([], contentLength: 1);

        // Assert
        await Assert.That(edit).Throws<HttpWireException>();
    }

    [Test]
    [Arguments(HeaderEditKind.Set, "Host", "other.test")]
    [Arguments(HeaderEditKind.Add, "transfer-encoding", "chunked")]
    [Arguments(HeaderEditKind.Remove, "Connection", null)]
    [Arguments(HeaderEditKind.Set, "X-Name", "line\r\nInjected: yes")]
    [Arguments(HeaderEditKind.Add, "Bad Name", "value")]
    [Arguments(HeaderEditKind.Set, "X-Name", null)]
    public async Task WithEdits_DisallowedEdit_Throws(
        HeaderEditKind kind, string name, string? value, CancellationToken cancellationToken)
    {
        // Arrange
        var head = await ReadAsync(Head, cancellationToken);
        HeaderEdit[] edits = [new HeaderEdit(HeaderEditKind.Set, "X-Valid", "first"), new HeaderEdit(kind, name, value)];

        // Act
        var edit = () => head.WithEdits(edits);

        // Assert
        await Assert.That(edit).Throws<HttpWireException>();
        await Assert.That(head.CaptureHeaders().Any(header => header.Name == "X-Valid")).IsFalse();
    }

    private static async Task<HttpWireHead> ReadAsync(string text, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(Encoding.ASCII.GetBytes(text));
        var input = HttpPipe.Open(stream);
        try
        {
            return await HttpWireHead.ReadAsync(input, cancellationToken)
                ?? throw new InvalidOperationException("The test head was empty.");
        }
        finally
        {
            await input.CompleteAsync();
        }
    }
}
