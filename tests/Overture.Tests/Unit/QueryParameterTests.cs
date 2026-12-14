using Overture.Desktop.Inspector;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class QueryParameterTests
{
    [Test]
    public async Task Parse_EscapedRepeatedAndValuelessParameters_DecodesThemInOrder()
    {
        // Arrange
        const string url = "https://example.com/search?q=a+b%21&tag=x&tag=y&flag&empty=&=nameless&bad=%zz#q=fragment";

        // Act
        var parameters = QueryParameter.Parse(url);

        // Assert
        await Assert.That(parameters).IsEquivalentTo(
        [
            new QueryParameter("q", "a b!"),
            new QueryParameter("tag", "x"),
            new QueryParameter("tag", "y"),
            new QueryParameter("flag", string.Empty),
            new QueryParameter("empty", string.Empty),
            new QueryParameter(string.Empty, "nameless"),
            new QueryParameter("bad", "%zz")
        ], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("https://example.com/path")]
    [Arguments("https://example.com/path?")]
    [Arguments("https://example.com/path#section?not=query")]
    public async Task Parse_NoQueryString_ReturnsNothing(string url)
    {
        // Act
        var parameters = QueryParameter.Parse(url);

        // Assert
        await Assert.That(parameters.Count).IsEqualTo(0);
    }
}
