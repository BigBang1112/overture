using Overture.Desktop.Inspector;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class HttpReasonPhraseTests
{
    [Test]
    [Arguments(200, "OK")]
    [Arguments(103, "Early Hints")]
    [Arguments(413, "Content Too Large")]
    [Arguments(505, "HTTP Version Not Supported")]
    public async Task For_RegisteredCode_ReturnsCurrentPhrase(int code, string phrase)
    {
        // Act
        var result = HttpReasonPhrase.For(code);

        // Assert
        await Assert.That(result).IsEqualTo(phrase);
    }

    [Test]
    public async Task For_UnregisteredCode_ReturnsEmptyText()
    {
        // Act
        var result = HttpReasonPhrase.For(599);

        // Assert
        await Assert.That(result).IsEmpty();
    }
}
