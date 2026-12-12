using System.IO.Compression;
using System.Text;
using Overture.Contracts.Captures;
using Overture.Desktop.Inspector;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class BodyFormatterTests
{
    [Test]
    public async Task Format_GzippedJsonBody_ReturnsDecodedIndentedJson()
    {
        // Arrange
        var compressed = Gzip("{\"name\":\"Příliš\",\"items\":[1,2]}"u8.ToArray());
        var body = new CapturedBody(compressed.Length, IsComplete: true);
        CapturedHeader[] headers =
        [
            new("Content-Type", "application/json; charset=utf-8"),
            new("Content-Encoding", "gzip")
        ];

        // Act
        var preview = BodyFormatter.Format(body, compressed, headers);

        // Assert
        await Assert.That(preview.Json)
            .IsEqualTo("{\n  \"name\": \"Příliš\",\n  \"items\": [\n    1,\n    2\n  ]\n}".ReplaceLineEndings());
        await Assert.That(preview.Note).IsEqualTo("Decoded from gzip.");
    }

    [Test]
    public async Task Format_JsonStillTransferring_SaysSoWithoutFormattingJson()
    {
        // Arrange
        var text = Encoding.UTF8.GetBytes("{\"items\":[" + string.Join(',', Enumerable.Range(0, 100)) + "]}");
        var body = new CapturedBody(40, IsComplete: false);
        CapturedHeader[] headers = [new("Content-Type", "application/json")];

        // Act
        var preview = BodyFormatter.Format(body, text[..40], headers);

        // Assert
        await Assert.That(preview.Note).IsEqualTo("The body is still transferring; this is the 40 B received so far.");
        await Assert.That(preview.Json).IsNull();
        await Assert.That(preview.LooksLikeJson).IsTrue();
    }

    [Test]
    public async Task Format_BinaryBody_ReturnsNoTextAndNamesTheContentType()
    {
        // Arrange
        byte[] bytes = [0x89, 0x50, 0x4E, 0x47, 0, 0, 0];
        var body = new CapturedBody(bytes.Length, IsComplete: true);
        CapturedHeader[] headers = [new("Content-Type", "image/png")];

        // Act
        var preview = BodyFormatter.Format(body, bytes, headers);

        // Assert
        await Assert.That(preview.Text).IsNull();
        await Assert.That(preview.Note).Contains("Binary body (image/png)");
    }

    [Test]
    public async Task LoadAsync_BodyFile_ReadsAndShowsTheWholeBody()
    {
        // Arrange
        var text = string.Concat(Enumerable.Repeat("0123456789abcdef\n", 20_000));
        var body = CapturedBodies.Write(Encoding.UTF8.GetBytes(text), "whole-text");
        CapturedHeader[] headers = [new("Content-Type", "text/plain; charset=utf-8")];

        // Act
        var preview = await BodyFormatter.LoadAsync(body, headers, force: false, CancellationToken.None);

        // Assert
        await Assert.That(preview.Text).IsEqualTo(text);
        await Assert.That(preview.Note).IsNull();
    }

    [Test]
    public async Task LoadAsync_BodyOverTextLimit_DefersUntilAsked()
    {
        // Arrange
        var body = new CapturedBody(BodyFormatter.AutomaticTextLimit + 1, IsComplete: true, "not-read.body");

        // Act
        var preview = await BodyFormatter.LoadAsync(body, [], force: false, CancellationToken.None);

        // Assert
        await Assert.That(preview.IsDeferred).IsTrue();
        await Assert.That(preview.Text).IsNull();
        await Assert.That(preview.Note).StartsWith("The body is 64 MB.");
    }

    [Test]
    public async Task BreakLongLines_LineOverDisplayLength_BreaksOnlyThatLine()
    {
        // Arrange
        var longLine = new string('x', BodyFormatter.DisplayLineLength + 10);
        var text = "short\n" + longLine + "\nend";

        // Act
        var display = BodyFormatter.BreakLongLines(text, out var broke);

        // Assert
        await Assert.That(broke).IsTrue();
        await Assert.That(display.Split('\n').Select(line => line.Length))
            .IsEquivalentTo(new[] { 5, BodyFormatter.DisplayLineLength, 10, 3 });
        await Assert.That(display.Replace("\n", string.Empty, StringComparison.Ordinal))
            .IsEqualTo(text.Replace("\n", string.Empty, StringComparison.Ordinal));
    }

    [Test]
    public async Task BreakLongLines_ShortLines_ReturnsTheSameText()
    {
        // Arrange
        const string text = "a\nb\nc";

        // Act
        var display = BodyFormatter.BreakLongLines(text, out var broke);

        // Assert
        await Assert.That(broke).IsFalse();
        await Assert.That(ReferenceEquals(display, text)).IsTrue();
    }

    [Test]
    public async Task Decode_GzippedTextWithLongLine_ReturnsWholeTextWithoutBreakingLines()
    {
        // Arrange
        var text = new string('x', BodyFormatter.DisplayLineLength * 2);
        var compressed = Gzip(Encoding.UTF8.GetBytes(text));
        var body = new CapturedBody(compressed.Length, IsComplete: true);
        CapturedHeader[] headers = [new("Content-Type", "text/plain"), new("Content-Encoding", "gzip")];

        // Act
        var decoded = BodyFormatter.Decode(body, compressed, headers, BodyFormatter.AutomaticTextLimit);

        // Assert
        await Assert.That(decoded.Text).IsEqualTo(text);
        await Assert.That(decoded.MediaType).IsEqualTo("text/plain");
        await Assert.That(decoded.Note).IsNull();
    }

    [Test]
    public async Task Decode_BinaryBody_ReturnsNoTextAndSaysWhy()
    {
        // Arrange
        byte[] bytes = [0x89, 0x50, 0x4E, 0x47, 0, 0, 0];
        var body = new CapturedBody(bytes.Length, IsComplete: true);
        CapturedHeader[] headers = [new("Content-Type", "image/png")];

        // Act
        var decoded = BodyFormatter.Decode(body, bytes, headers, BodyFormatter.AutomaticTextLimit);

        // Assert
        await Assert.That(decoded.Text).IsNull();
        await Assert.That(decoded.Note).IsEqualTo("The body is binary (image/png, 7 B).");
    }

    private static byte[] Gzip(byte[] data)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest))
        {
            gzip.Write(data);
        }

        return output.ToArray();
    }
}
