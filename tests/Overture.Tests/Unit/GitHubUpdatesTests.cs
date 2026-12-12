using Overture.Desktop.Updates;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class GitHubUpdatesTests
{
    [Test]
    public async Task ForThisCopy_NotInstalledByTheInstaller_ReturnsNull()
    {
        // Arrange
        // The tests start without Program.Main, from a build folder.

        // Act
        var updates = GitHubUpdates.ForThisCopy();

        // Assert
        await Assert.That(updates).IsNull();
    }
}
