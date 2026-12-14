using Overture.Desktop.Rules;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class LineDiffTests
{
    [Test]
    public async Task Compare_ChangedLine_ShowsTheRemovalBeforeTheAddition()
    {
        // Act
        var lines = LineDiff.Compare("a\nb\nc\n", "a\nB\nc\nd\n");

        // Assert
        await Assert.That(lines.Select(line => line.Display)).IsEquivalentTo(
            ["  a", "- b", "+ B", "  c", "+ d"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task Compare_LongUnchangedRuns_KeepsContextAroundChanges()
    {
        // Arrange
        var before = string.Join('\n', Enumerable.Range(1, 20).Select(number => $"line {number}"));
        var after = before.Replace("line 10", "line ten", StringComparison.Ordinal);

        // Act
        var lines = LineDiff.Compare(before, after, context: 2);

        // Assert
        await Assert.That(lines.Select(line => line.Display)).IsEquivalentTo(
            ["⋯ 7 unchanged lines", "  line 8", "  line 9", "- line 10", "+ line ten", "  line 11", "  line 12", "⋯ 8 unchanged lines"],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task Compare_DifferentLineEndings_TreatsThemAsTheSame()
    {
        // Act
        var lines = LineDiff.Compare("a\r\nb\r\n", "a\nb\n");

        // Assert
        await Assert.That(lines.Any(line => line.Kind is DiffLineKind.Added or DiffLineKind.Removed)).IsFalse();
    }
}
