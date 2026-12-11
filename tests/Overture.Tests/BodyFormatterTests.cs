using System.IO.Compression;
using System.Text;
using Overture.Contracts;
using Overture.Desktop.Views;

namespace Overture.Tests;

public sealed class BodyFormatterTests
{
    [Test]
    public async Task JsonIsDecodedAndIndented()
    {
        var json = "{\"name\":\"Příliš\",\"items\":[1,2]}"u8.ToArray();
        var preview = BodyFormatter.Format(
            new CapturedBody(Gzip(json), Gzip(json).Length, IsComplete: true),
            [new CapturedHeader("Content-Type", "application/json; charset=utf-8"), new CapturedHeader("Content-Encoding", "gzip")]);

        await Assert.That(preview.Json).IsEqualTo("{\n  \"name\": \"Příliš\",\n  \"items\": [\n    1,\n    2\n  ]\n}".ReplaceLineEndings());
        await Assert.That(preview.Note).IsEqualTo("Decoded from gzip.");
    }

    [Test]
    public async Task TruncatedPreviewsAreLabeled()
    {
        var text = Encoding.UTF8.GetBytes("{\"items\":[" + string.Join(',', Enumerable.Range(0, 100)) + "]}");
        var preview = BodyFormatter.Format(
            new CapturedBody(text[..40], text.Length, IsComplete: true),
            [new CapturedHeader("Content-Type", "application/json")]);

        await Assert.That(preview.Note).StartsWith("Showing the first 40 B of");
        await Assert.That(preview.Json).IsNull();
        await Assert.That(preview.LooksLikeJson).IsTrue();
    }

    [Test]
    public async Task BinaryBodiesAreNotShownAsText()
    {
        var preview = BodyFormatter.Format(
            new CapturedBody([0x89, 0x50, 0x4E, 0x47, 0, 0, 0], 7, IsComplete: true),
            [new CapturedHeader("Content-Type", "image/png")]);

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
