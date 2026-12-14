using Overture.Desktop.Inspector;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class SearchHighlightTests
{
    [Test]
    public async Task Find_TermInTextIgnoringCase_ReturnsEachOccurrence()
    {
        // Arrange
        const string text = "Token: abc; token=ABC";

        // Act
        var matches = SearchHighlight.Find(text, "abc").ToList();

        // Assert
        await Assert.That(matches).IsEquivalentTo([7, 18]);
    }

    [Test]
    public async Task Find_RepeatingTerm_DoesNotOverlap()
    {
        // Arrange
        const string text = "aaaa";

        // Act
        var matches = SearchHighlight.Find(text, "aa").ToList();

        // Assert
        await Assert.That(matches).IsEquivalentTo([0, 2]);
    }

    [Test]
    [Arguments(null)]
    [Arguments("")]
    public async Task Find_NoTerm_ReturnsNothing(string? term)
    {
        // Arrange
        const string text = "anything";

        // Act
        var matches = SearchHighlight.Find(text, term).ToList();

        // Assert
        await Assert.That(matches).IsEmpty();
    }
}
