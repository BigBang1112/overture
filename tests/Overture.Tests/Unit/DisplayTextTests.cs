using Overture.Desktop.Inspector;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class DisplayTextTests
{
    [Test]
    public async Task Create_ShortLines_KeepsTheSameText()
    {
        // Arrange
        const string text = "a\nb\r\nc";

        // Act
        var display = DisplayText.Create(text);

        // Assert
        await Assert.That(display.HasBreaks).IsFalse();
        await Assert.That(ReferenceEquals(display.Text, text)).IsTrue();
    }

    [Test]
    public async Task Create_LongLineWithoutSpaces_BreaksAtTheLimit()
    {
        // Arrange
        var text = "short\n" + new string('x', DisplayText.MaxLineLength + 10) + "\r\nend";

        // Act
        var display = DisplayText.Create(text);

        // Assert
        await Assert.That(display.HasBreaks).IsTrue();
        await Assert.That(display.Text.Split('\n').Select(line => line.TrimEnd('\r').Length))
            .IsEquivalentTo(new[] { 5, DisplayText.MaxLineLength, 10, 3 });
    }

    [Test]
    public async Task Create_LongLineWithSpaces_BreaksAfterTheLastSpaceBeforeTheLimit()
    {
        // Arrange
        var word = new string('x', 99) + " ";
        var text = string.Concat(Enumerable.Repeat(word, (DisplayText.MaxLineLength / word.Length) + 5));

        // Act
        var display = DisplayText.Create(text);

        // Assert
        var firstLine = display.Text[..display.Text.IndexOf('\n', StringComparison.Ordinal)];
        await Assert.That(firstLine.Length % word.Length).IsEqualTo(0);
        await Assert.That(firstLine.Length).IsLessThanOrEqualTo(DisplayText.MaxLineLength);
    }

    [Test]
    public async Task Create_SurrogatePairAtTheLimit_KeepsThePairTogether()
    {
        // Arrange
        var text = new string('x', DisplayText.MaxLineLength - 1) + "😀" + new string('x', 10);

        // Act
        var display = DisplayText.Create(text);

        // Assert
        await Assert.That(display.Text.Split('\n')[1]).StartsWith("😀");
    }

    [Test]
    public async Task Original_RangeAcrossBreaks_ReturnsTheTextWithoutThem()
    {
        // Arrange
        var text = "start\n" + string.Concat(Enumerable.Range(0, 5_000).Select(number => $"{number},")) + "\nend";
        var display = DisplayText.Create(text);

        // Act
        var whole = display.Original(0, display.Text.Length);
        var middle = display.Original(3, display.Text.Length - 6);

        // Assert
        await Assert.That(display.HasBreaks).IsTrue();
        await Assert.That(whole).IsEqualTo(text);
        await Assert.That(middle).IsEqualTo(text[3..^3]);
    }
}
