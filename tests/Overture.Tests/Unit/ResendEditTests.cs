using Overture.Contracts.Captures;
using Overture.Desktop.Resend;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class ResendEditTests
{
    private static readonly ResendDraft EditableDraft = new("GET", "https://example.com/", string.Empty, string.Empty, null, null);

    [Test]
    public async Task TryParseHeaders_LinesWithBlanksAndManagedHeaders_KeepsTheRestInOrder()
    {
        // Arrange
        const string text = "Accept: text/html\r\n\r\nHost: other.example\nX-Empty:\n  \nContent-Length: 4\nX-Trace:  a: b  ";

        // Act
        var failure = ResendEdit.TryParseHeaders(text, out var headers);

        // Assert
        await Assert.That(failure).IsNull();
        await Assert.That(headers).IsEquivalentTo(
            [new CapturedHeader("Accept", "text/html"), new CapturedHeader("X-Empty", ""), new CapturedHeader("X-Trace", "a: b")]);
    }

    [Test]
    [Arguments("Accept text/html")]
    [Arguments(": value")]
    [Arguments("Bad Name: value")]
    public async Task TryParseHeaders_LineWithoutAValidName_ReportsTheLine(string line)
    {
        // Arrange
        var text = "Accept: */*\n" + line;

        // Act
        var failure = ResendEdit.TryParseHeaders(text, out _);

        // Assert
        await Assert.That(failure).StartsWith("Header line 2 ");
    }

    [Test]
    public async Task TryCreate_ValidFields_TrimsThemAndKeepsTheEditedBody()
    {
        // Act
        var failure = ResendEdit.TryCreate(
            EditableDraft, " POST ", " http://example.com/items ", "X-A: 1", "{\"a\":1}", out var edit);

        // Assert
        await Assert.That(failure).IsNull();
        await Assert.That(edit).IsNotNull();
        await Assert.That(edit!.Method).IsEqualTo("POST");
        await Assert.That(edit.Url).IsEqualTo("http://example.com/items");
        await Assert.That(edit.BodyText).IsEqualTo("{\"a\":1}");
        await Assert.That(edit.KeptBody).IsNull();
    }

    [Test]
    [Arguments("GE T", "https://example.com/", "method")]
    [Arguments("CONNECT", "https://example.com/", "CONNECT")]
    [Arguments("GET", "ftp://example.com/", "URL")]
    [Arguments("GET", "/relative", "URL")]
    [Arguments("GET", "https://user:secret@example.com/", "user name")]
    public async Task TryCreate_InvalidMethodOrUrl_ExplainsTheProblem(string method, string url, string mentioned)
    {
        // Act
        var failure = ResendEdit.TryCreate(EditableDraft, method, url, string.Empty, string.Empty, out var edit);

        // Assert
        await Assert.That(failure).Contains(mentioned);
        await Assert.That(edit).IsNull();
    }

    [Test]
    public async Task TryCreate_BodyThatCannotBeSent_ReportsTheDraftsNote()
    {
        // Arrange
        var draft = EditableDraft with { BodyText = null, BodyNote = "The body wasn't captured in full." };

        // Act
        var failure = ResendEdit.TryCreate(draft, "GET", "https://example.com/", string.Empty, null, out var edit);

        // Assert
        await Assert.That(failure).IsEqualTo("The body wasn't captured in full.");
        await Assert.That(edit).IsNull();
    }

    [Test]
    public async Task WriteBodyAsync_KeptBody_CopiesOnlyTheCapturedLength()
    {
        // Arrange
        var folder = Directory.CreateTempSubdirectory("overture-resend-").FullName;
        try
        {
            var captured = Path.Combine(folder, "captured.body");
            await File.WriteAllBytesAsync(captured, [1, 2, 3, 4, 5]);
            var edit = new ResendEdit("POST", "https://example.com/", [], null, new CapturedBody(3, true, captured));

            // Act
            var file = await edit.WriteBodyAsync(folder, CancellationToken.None);

            // Assert
            await Assert.That(file).IsNotNull();
            await Assert.That(Path.GetDirectoryName(file)).IsEqualTo(Path.Combine(folder, "resend"));
            await Assert.That(await File.ReadAllBytesAsync(file!)).IsEquivalentTo(new byte[] { 1, 2, 3 });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    public async Task WriteBodyAsync_EmptyEditedBody_WritesNoFile()
    {
        // Arrange
        var edit = new ResendEdit("GET", "https://example.com/", [], string.Empty, null);

        // Act
        var file = await edit.WriteBodyAsync(Path.Combine(Path.GetTempPath(), "unused"), CancellationToken.None);

        // Assert
        await Assert.That(file).IsNull();
    }
}
