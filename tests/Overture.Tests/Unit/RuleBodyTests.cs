using System.IO.Pipelines;
using Overture.Contracts.Rules;
using Overture.Proxy.Rules;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class RuleBodyTests
{
    [Test]
    public async Task TryCreate_InlineLength_KeepsBodyOffDisk(CancellationToken cancellationToken)
    {
        // Arrange
        var folder = Path.Combine(TestEnvironment.CreateDataDirectory(), "rules");
        var input = PipeReader.Create(new MemoryStream("abc"u8.ToArray()));

        // Act
        using var body = RuleBody.TryCreate(3, folder, RuleLimits.DefaultBodyLimit, out var failure)!;
        await body.ReadAsync(input, cancellationToken);

        // Assert
        await Assert.That(failure).IsNull();
        await Assert.That(body.InlineOriginal).IsEquivalentTo("abc"u8.ToArray());
        await Assert.That(body.OriginalPath).IsNull();
        await Assert.That(Directory.Exists(folder)).IsFalse();
    }

    [Test]
    public async Task ReadAsync_LongBody_StoresItInAFileDeletedOnDispose(CancellationToken cancellationToken)
    {
        // Arrange
        var folder = Path.Combine(TestEnvironment.CreateDataDirectory(), "rules");
        var original = Enumerable.Repeat((byte)'z', RuleLimits.InlineBodyLength + 1).ToArray();
        var body = RuleBody.TryCreate(original.Length, folder, RuleLimits.DefaultBodyLimit, out _)!;

        // Act
        await body.ReadAsync(PipeReader.Create(new MemoryStream(original)), cancellationToken);
        var path = body.OriginalPath!;
        var stored = await ReadSharedAsync(path, cancellationToken);
        using var forwarded = new MemoryStream();
        await body.WriteToAsync(forwarded, null, cancellationToken);
        body.Dispose();

        // Assert
        await Assert.That(body.InlineOriginal).IsNull();
        await Assert.That(stored.AsSpan().SequenceEqual(original)).IsTrue();
        await Assert.That(forwarded.ToArray().AsSpan().SequenceEqual(original)).IsTrue();
        await Assert.That(File.Exists(path)).IsFalse();
    }

    [Test]
    public async Task Replace_ReplacementFile_ForwardsItAndDeletesItOnDispose(CancellationToken cancellationToken)
    {
        // Arrange
        var folder = TestEnvironment.CreateDataDirectory();
        var path = Path.Combine(folder, "7.body");
        await File.WriteAllBytesAsync(path, "replacement"u8.ToArray(), cancellationToken);
        var body = RuleBody.TryCreate(0, folder, RuleLimits.DefaultBodyLimit, out _)!;
        await body.ReadAsync(PipeReader.Create(new MemoryStream()), cancellationToken);

        // Act
        body.Replace(ReplacementFile.TryOpen(path, "replacement"u8.Length)!);
        using var forwarded = new MemoryStream();
        await body.WriteToAsync(forwarded, null, cancellationToken);
        body.Dispose();

        // Assert
        await Assert.That(forwarded.ToArray()).IsEquivalentTo("replacement"u8.ToArray());
        await Assert.That(File.Exists(path)).IsFalse();
    }

    [Test]
    public async Task TryOpen_WrongLength_DeletesTheFile(CancellationToken cancellationToken)
    {
        // Arrange
        var path = Path.Combine(TestEnvironment.CreateDataDirectory(), "3.body");
        await File.WriteAllBytesAsync(path, "partial"u8.ToArray(), cancellationToken);

        // Act
        var file = ReplacementFile.TryOpen(path, 100);

        // Assert
        await Assert.That(file).IsNull();
        await Assert.That(File.Exists(path)).IsFalse();
    }

    private static async Task<byte[]> ReadSharedAsync(string path, CancellationToken cancellationToken)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var copy = new MemoryStream();
        await file.CopyToAsync(copy, cancellationToken);
        return copy.ToArray();
    }
}
