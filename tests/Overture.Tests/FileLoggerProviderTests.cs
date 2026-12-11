using System.Text.Json;
using Microsoft.Extensions.Logging;
using Overture.Desktop.Logging;

namespace Overture.Tests;

public sealed class FileLoggerProviderTests
{
    [Test]
    public async Task LogsAreJsonLinesInSizeLimitedRotatingFiles()
    {
        var directory = Path.Combine(Path.GetTempPath(), "Overture.Tests", Guid.NewGuid().ToString("N"));
        const long maxFileSize = 2048;
        try
        {
            using (var provider = new FileLoggerProvider(directory, maxFileSize))
            {
                var logger = provider.CreateLogger("Overture.Tests");
                for (var index = 0; index < 200; index++)
                {
                    logger.LogInformation("Entry {Index} of {Total}", index, 200);
                }

                logger.LogDebug("Below the minimum level");
            }

            string[] files = Directory.GetFiles(directory).Select(file => Path.GetFileName(file)).Order(StringComparer.Ordinal).ToArray();
            await Assert.That(files).IsEquivalentTo(new[] { "overture.1.log", "overture.2.log", "overture.log" });

            foreach (var file in Directory.GetFiles(directory))
            {
                await Assert.That(new FileInfo(file).Length <= maxFileSize).IsTrue();
                foreach (var line in await File.ReadAllLinesAsync(file))
                {
                    using var entry = JsonDocument.Parse(line);
                    await Assert.That(entry.RootElement.GetProperty("Category").GetString()).IsEqualTo("Overture.Tests");
                    await Assert.That(entry.RootElement.GetProperty("State").GetProperty("Total").GetInt32()).IsEqualTo(200);
                }
            }

            var newest = await File.ReadAllLinesAsync(Path.Combine(directory, "overture.log"));
            await Assert.That(newest[^1]).Contains("Entry 199 of 200");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
