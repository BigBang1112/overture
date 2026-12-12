using System.Text.Json;
using Microsoft.Extensions.Logging;
using Overture.Desktop.Logging;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class FileLoggerProviderTests
{
    private const long MaxFileSize = 2048;
    private readonly string _directory = Path.Combine(TestEnvironment.Root, "logger-" + Guid.NewGuid().ToString("N"));

    [After(HookType.Test)]
    public void DeleteDirectory()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Test]
    public async Task Log_EntriesExceedMaxFileSize_KeepsThreeRotatedFilesWithinTheLimit()
    {
        // Arrange
        using (var provider = new FileLoggerProvider(_directory, MaxFileSize))
        {
            var logger = provider.CreateLogger("Overture.Tests");

            // Act
            WriteEntries(logger, 200);
        }

        // Assert
        var files = Directory.GetFiles(_directory).Select(file => Path.GetFileName(file)!).Order(StringComparer.Ordinal).ToArray();
        await Assert.That(files).IsEquivalentTo(new[] { "overture.1.log", "overture.2.log", "overture.log" });
        await Assert.That(Directory.GetFiles(_directory).All(file => new FileInfo(file).Length <= MaxFileSize)).IsTrue();
        var newest = await File.ReadAllLinesAsync(Path.Combine(_directory, FileLoggerProvider.FileName));
        await Assert.That(newest[^1]).Contains("Entry 199 of 200");
    }

    [Test]
    public async Task Log_InformationEntry_WritesOneJsonLineWithCategoryAndState()
    {
        // Arrange
        using (var provider = new FileLoggerProvider(_directory, MaxFileSize))
        {
            var logger = provider.CreateLogger("Overture.Tests");

            // Act
            WriteEntries(logger, 1);
        }

        // Assert
        var lines = await File.ReadAllLinesAsync(Path.Combine(_directory, FileLoggerProvider.FileName));
        await Assert.That(lines.Length).IsEqualTo(1);
        using var entry = JsonDocument.Parse(lines[0]);
        await Assert.That(entry.RootElement.GetProperty("Category").GetString()).IsEqualTo("Overture.Tests");
        await Assert.That(entry.RootElement.GetProperty("State").GetProperty("Total").GetInt32()).IsEqualTo(1);
    }

    [Test]
    public async Task Log_BelowInformationLevel_WritesNothing()
    {
        // Arrange
        using (var provider = new FileLoggerProvider(_directory, MaxFileSize))
        {
            var logger = provider.CreateLogger("Overture.Tests");

            // Act
            logger.LogDebug("Below the minimum level");
            logger.LogTrace("Below the minimum level");
        }

        // Assert
        var path = Path.Combine(_directory, FileLoggerProvider.FileName);
        await Assert.That(!File.Exists(path) || new FileInfo(path).Length == 0).IsTrue();
    }

    private static void WriteEntries(ILogger logger, int total)
    {
        for (var index = 0; index < total; index++)
        {
            logger.LogInformation("Entry {Index} of {Total}", index, total);
        }
    }
}
