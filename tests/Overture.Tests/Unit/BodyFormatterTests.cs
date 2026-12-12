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
        var body = new CapturedBody(compressed, compressed.Length, IsComplete: true);
        CapturedHeader[] headers =
        [
            new("Content-Type", "application/json; charset=utf-8"),
            new("Content-Encoding", "gzip")
        ];

        // Act
        var preview = BodyFormatter.Format(body, headers);

        // Assert
        await Assert.That(preview.Json)
            .IsEqualTo("{\n  \"name\": \"Příliš\",\n  \"items\": [\n    1,\n    2\n  ]\n}".ReplaceLineEndings());
        await Assert.That(preview.Note).IsEqualTo("Decoded from gzip.");
    }

    [Test]
    public async Task Format_TruncatedJsonPreview_LabelsTruncationWithoutFormattingJson()
    {
        // Arrange
        var text = Encoding.UTF8.GetBytes("{\"items\":[" + string.Join(',', Enumerable.Range(0, 100)) + "]}");
        var body = new CapturedBody(text[..40], text.Length, IsComplete: true);
        CapturedHeader[] headers = [new("Content-Type", "application/json")];

        // Act
        var preview = BodyFormatter.Format(body, headers);

        // Assert
        await Assert.That(preview.Note).StartsWith("Showing the first 40 B of");
        await Assert.That(preview.Json).IsNull();
        await Assert.That(preview.LooksLikeJson).IsTrue();
    }

    [Test]
    public async Task Format_BinaryBody_ReturnsNoTextAndNamesTheContentType()
    {
        // Arrange
        var body = new CapturedBody([0x89, 0x50, 0x4E, 0x47, 0, 0, 0], 7, IsComplete: true);
        CapturedHeader[] headers = [new("Content-Type", "image/png")];

        // Act
        var preview = BodyFormatter.Format(body, headers);

        // Assert
        await Assert.That(preview.Text).IsNull();
        await Assert.That(preview.Note).Contains("Binary body (image/png)");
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
