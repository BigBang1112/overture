using System.Text;
using Overture.Proxy;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class HeaderEncodingTests
{
    [Test]
    public async Task ForDisplay_Utf8BytesCarriedAsLatin1_ReturnsUtf8Text()
    {
        // Arrange
        const string text = "Pivoňka žluťoučký";
        var carried = HeaderEncoding.Transparent.GetString(Encoding.UTF8.GetBytes(text));

        // Act
        var shown = HeaderEncoding.ForDisplay(carried);

        // Assert
        await Assert.That(shown).IsEqualTo(text);
    }

    [Test]
    public async Task ForDisplay_BytesThatAreNotUtf8_ReturnsLatin1Text()
    {
        // Arrange
        const string latin1 = "caf\u00E9";

        // Act
        var shown = HeaderEncoding.ForDisplay(latin1);

        // Assert
        await Assert.That(shown).IsEqualTo(latin1);
    }

    [Test]
    public async Task ForDisplay_AsciiValue_ReturnsSameInstance()
    {
        // Arrange
        const string ascii = "curl/7.54.1";

        // Act
        var shown = HeaderEncoding.ForDisplay(ascii);

        // Assert
        await Assert.That(shown).IsSameReferenceAs(ascii);
    }

    [Test]
    public async Task Transparent_EveryByteValue_RoundTripsUnchanged()
    {
        // Arrange
        var bytes = Enumerable.Range(0, 256).Select(value => (byte)value).ToArray();

        // Act
        var roundTripped = HeaderEncoding.Transparent.GetBytes(HeaderEncoding.Transparent.GetString(bytes));

        // Assert
        await Assert.That(roundTripped).IsEquivalentTo(bytes);
    }
}
