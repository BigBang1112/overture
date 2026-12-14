using System.Text;
using Overture.Contracts.Captures;
using Overture.Desktop.Inspector;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class XmlBodyFormatterTests
{
    [Test]
    public async Task Format_XmlWithTextTrailer_PreservesTrailingText()
    {
        // Arrange
        const string document = "<?xml version=\"1.0\" encoding=\"iso-8859-1\"?>\r\n<root value=\"café>b\"/>";
        const string trailer = "\r\nend=ready";
        var bytes = Encoding.Latin1.GetBytes(document + trailer);
        var body = new CapturedBody(bytes.Length, IsComplete: true);

        // Act
        var preview = BodyFormatter.Format(body, bytes, [new CapturedHeader("Content-Type", "application/xml")]);

        // Assert
        await Assert.That(preview.Xml!.Formatted).Contains("café");
        await Assert.That(preview.Xml.Formatted).DoesNotContain("end=ready");
        await Assert.That(preview.Xml.TrailingData).IsEqualTo(trailer);
        await Assert.That(preview.Xml.HasTrailingBytes).IsFalse();
        await Assert.That(preview.Text).IsEqualTo(document + trailer);
    }

    [Test]
    public async Task Format_Utf16XmlWithBinaryTrailer_PreservesExactTrailingBytes()
    {
        // Arrange
        const string document = "<root>\r\n<item>payload</item>\r\n</root>";
        byte[] bytes = [.. Encoding.Unicode.Preamble, .. Encoding.Unicode.GetBytes(document), 0x00, 0xFF, 0x41];
        var body = new CapturedBody(bytes.Length, IsComplete: true);

        // Act
        var preview = BodyFormatter.Format(body, bytes, [new CapturedHeader("Content-Type", "application/octet-stream")]);

        // Assert
        await Assert.That(preview.Xml!.Formatted).Contains("<item>payload</item>");
        await Assert.That(preview.Xml.HasTrailingBytes).IsTrue();
        await Assert.That(preview.Xml.TrailingBytes.Span.SequenceEqual(new byte[] { 0x00, 0xFF, 0x41 })).IsTrue();
        await Assert.That(preview.Xml.TrailingOffset).IsEqualTo(bytes.Length - 3);
        await Assert.That(preview.Text).IsEqualTo(Encoding.Unicode.GetString(bytes.AsSpan(Encoding.Unicode.Preamble.Length)));
        await Assert.That(preview.Text).DoesNotContain("Trailing data");
    }

    [Test]
    public async Task Format_XmlDocumentWithEpilogue_KeepsItInFormattedXml()
    {
        // Arrange
        var bytes = "<root><item/></root>\n<!-- end -->"u8.ToArray();
        var body = new CapturedBody(bytes.Length, IsComplete: true);

        // Act
        var preview = BodyFormatter.Format(body, bytes, [new CapturedHeader("Content-Type", "application/test+xml")]);

        // Assert
        await Assert.That(preview.Xml!.Formatted).Contains("<!-- end -->");
        await Assert.That(preview.Xml.TrailingData).IsNull();
    }

    [Test]
    [Arguments("<root><item>")]
    [Arguments("<!DOCTYPE root><root/>")]
    public async Task Format_UnformattableXml_KeepsRawPreview(string xml)
    {
        // Arrange
        var bytes = Encoding.UTF8.GetBytes(xml);
        var body = new CapturedBody(bytes.Length, IsComplete: true);

        // Act
        var preview = BodyFormatter.Format(body, bytes, [new CapturedHeader("Content-Type", "text/xml")]);

        // Assert
        await Assert.That(preview.Xml!.Formatted).IsNull();
        await Assert.That(preview.Text).IsEqualTo(xml);
    }
}
