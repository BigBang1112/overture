using System.Text;
using Overture.Contracts.Captures;
using Overture.Desktop.Inspector;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class BodyViewTests
{
    [Test]
    public async Task Choose_JsonBody_ShowsItFormatted()
    {
        // Arrange
        var (body, preview) = Prepare("""{"name":"overture"}""", "application/json");

        // Act
        var view = BodyView.Choose(body, preview, image: null, loading: false);

        // Assert
        await Assert.That(view.Kind).IsEqualTo(BodyViewKind.Json);
        await Assert.That(view.Text).Contains("\"name\": \"overture\"");
        await Assert.That(view.FillsSpace).IsTrue();
        await Assert.That(view.Syntax).IsEqualTo(".json");
    }

    [Test]
    public async Task Choose_InvalidJson_ShowsTextAndSaysWhy()
    {
        // Arrange
        var (body, preview) = Prepare("""{"name":""", "application/json");

        // Act
        var view = BodyView.Choose(body, preview, image: null, loading: false);

        // Assert
        await Assert.That(view.Kind).IsEqualTo(BodyViewKind.Text);
        await Assert.That(view.Note).IsEqualTo("Not valid JSON.");
        await Assert.That(view.Syntax).IsEqualTo(".json");
    }

    [Test]
    public async Task Choose_XmlBody_ShowsItFormatted()
    {
        // Arrange
        var (body, preview) = Prepare("<root><item>sample</item></root>", "application/xml");

        // Act
        var view = BodyView.Choose(body, preview, image: null, loading: false);

        // Assert
        await Assert.That(view.Kind).IsEqualTo(BodyViewKind.Xml);
        await Assert.That(view.Xml!.Formatted).Contains("<item>sample</item>");
        await Assert.That(view.Note).IsNull();
    }

    [Test]
    public async Task Choose_XmlWithTrailingText_SaysWhereTheTrailingDataIs()
    {
        // Arrange
        var (body, preview) = Prepare("<root><item>sample</item></root>\nafter", "application/xml");

        // Act
        var view = BodyView.Choose(body, preview, image: null, loading: false);

        // Assert
        await Assert.That(view.Kind).IsEqualTo(BodyViewKind.Xml);
        await Assert.That(view.Note).IsEqualTo("Data after the XML is shown below.");
    }

    [Test]
    public async Task Choose_PlainText_ShowsTextWithoutANote()
    {
        // Arrange
        var (body, preview) = Prepare("hello", "text/plain");

        // Act
        var view = BodyView.Choose(body, preview, image: null, loading: false);

        // Assert
        await Assert.That(view.Kind).IsEqualTo(BodyViewKind.Text);
        await Assert.That(view.Text).IsEqualTo("hello");
        await Assert.That(view.Note).IsNull();
        await Assert.That(view.Syntax).IsNull();
    }

    [Test]
    [Arguments("text/html", "<p>hello</p>", ".html")]
    [Arguments("text/css", "p { color: red; }", ".css")]
    [Arguments("application/javascript", "let a = 1;", ".js")]
    public async Task Choose_TextOfAKnownType_HighlightsItByType(string contentType, string text, string syntax)
    {
        // Arrange
        var (body, preview) = Prepare(text, contentType);

        // Act
        var view = BodyView.Choose(body, preview, image: null, loading: false, mediaType: contentType);

        // Assert
        await Assert.That(view.Kind).IsEqualTo(BodyViewKind.Text);
        await Assert.That(view.Syntax).IsEqualTo(syntax);
    }

    [Test]
    public async Task Choose_BinaryBody_ShowsHex()
    {
        // Arrange
        byte[] bytes = [0x89, 0x50, 0x4E, 0x47, 0x00, 0x01, 0x02];
        var body = CapturedBodies.Write(bytes, "binary-view");
        var preview = BodyFormatter.Format(body, bytes, Headers("application/octet-stream"));

        // Act
        var view = BodyView.Choose(body, preview, image: null, loading: false);

        // Assert
        await Assert.That(view.Kind).IsEqualTo(BodyViewKind.Hex);
        await Assert.That(view.Hex!.Body).IsEqualTo(body);
        await Assert.That(view.Note).IsNull();
    }

    [Test]
    public async Task Choose_NoBody_SaysSoInOneLine()
    {
        // Arrange
        var preview = BodyFormatter.Format(null, [], []);

        // Act
        var view = BodyView.Choose(body: null, preview, image: null, loading: false);

        // Assert
        await Assert.That(view.Kind).IsEqualTo(BodyViewKind.Message);
        await Assert.That(view.Note).IsEqualTo("No body.");
        await Assert.That(view.FillsSpace).IsFalse();
    }

    [Test]
    public async Task Choose_EmptyBody_SaysThereIsNoBody()
    {
        // Arrange
        var body = new CapturedBody(0, IsComplete: true);
        var preview = BodyFormatter.Format(body, [], []);

        // Act
        var view = BodyView.Choose(body, preview, image: null, loading: false);

        // Assert
        await Assert.That(view.Note).IsEqualTo("No body.");
    }

    [Test]
    [Arguments(false, "Waiting for the body.")]
    [Arguments(true, "The request ended before any of the body arrived.")]
    public async Task Choose_NoBytesYet_WaitsOnlyWhileTheRequestRuns(bool interrupted, string expected)
    {
        // Arrange
        var body = new CapturedBody(0, IsComplete: false) { IsInterrupted = interrupted };
        var preview = BodyFormatter.Format(body, [], []);

        // Act
        var view = BodyView.Choose(body, preview, image: null, loading: false);

        // Assert
        await Assert.That(view.Note).IsEqualTo(expected);
        await Assert.That(new HexBodyPreview(body).Note).IsEqualTo(expected);
    }

    [Test]
    public async Task Choose_StillLoading_SaysSo()
    {
        // Arrange
        var (body, preview) = Prepare("hello", "text/plain");

        // Act
        var view = BodyView.Choose(body, preview, image: null, loading: true);

        // Assert
        await Assert.That(view.Kind).IsEqualTo(BodyViewKind.Message);
        await Assert.That(view.Note).IsEqualTo("Loading…");
    }

    [Test]
    public async Task LoadAsync_ContentEncodedImage_ReturnsNull()
    {
        // Arrange
        var body = CapturedBodies.Write([0x1F, 0x8B, 0x08], "encoded-image");
        CapturedHeader[] headers = [new("Content-Type", "image/png"), new("Content-Encoding", "gzip")];

        // Act
        var image = await ImagePreview.LoadAsync(body, headers, CancellationToken.None);

        // Assert
        await Assert.That(image).IsNull();
    }

    private static (CapturedBody Body, BodyPreview Preview) Prepare(string text, string contentType)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var body = CapturedBodies.Write(bytes, "body-view");
        return (body, BodyFormatter.Format(body, bytes, Headers(contentType)));
    }

    private static CapturedHeader[] Headers(string contentType)
    {
        return [new CapturedHeader("Content-Type", contentType)];
    }
}
