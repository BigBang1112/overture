using Overture.Contracts;
using Overture.Desktop;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class DesktopLockTests
{
    private readonly string _directory = Path.Combine(TestEnvironment.Root, "lock-" + Guid.NewGuid().ToString("N"));

    [After(HookType.Test)]
    public void DeleteDirectory()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Test]
    public async Task TryTake_WhileAnotherHoldsTheLock_ReturnsNull()
    {
        // Arrange
        using var first = DesktopLock.TryTake(new DataFolder(_directory));

        // Act
        using var second = DesktopLock.TryTake(new DataFolder(_directory));

        // Assert
        await Assert.That(first).IsNotNull();
        await Assert.That(second).IsNull();
    }

    [Test]
    public async Task TryTake_AfterTheHolderReleasesIt_TakesTheLock()
    {
        // Arrange
        DesktopLock.TryTake(new DataFolder(_directory))!.Dispose();

        // Act
        using var next = DesktopLock.TryTake(new DataFolder(_directory));

        // Assert
        await Assert.That(next).IsNotNull();
    }
}
