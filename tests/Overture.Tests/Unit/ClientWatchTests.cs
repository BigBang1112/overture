using Overture.Proxy.Http;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class ClientWatchTests
{
    [Test]
    public async Task Look_SeemsClosedOnceDuringAnUpload_DoesNotSayTheClientLeft()
    {
        // Arrange
        var watch = new ClientWatch();

        // Act
        Look(watch, seemsClosed: true, isUploaded: false, second: 1);
        Look(watch, seemsClosed: false, isUploaded: false, second: 2);
        Look(watch, seemsClosed: false, isUploaded: true, second: 3);

        // Assert
        await Assert.That(watch.LeftAt).IsNull();
        await Assert.That(watch.IsGone).IsFalse();
    }

    [Test]
    public async Task Look_ClosedAfterTheUpload_SaysSoAtOnceButStillWaits()
    {
        // Arrange
        var watch = new ClientWatch();

        // Act
        Look(watch, seemsClosed: true, isUploaded: true, second: 1);

        // Assert
        await Assert.That(watch.LeftAt).IsEqualTo(TimeSpan.FromSeconds(1));
        await Assert.That(watch.IsGone).IsFalse();
    }

    [Test]
    public async Task Look_StaysClosedDuringAnUpload_GivesUpAndDatesItToTheFirstLook()
    {
        // Arrange
        var watch = new ClientWatch();
        Look(watch, seemsClosed: true, isUploaded: false, second: 1);
        Look(watch, seemsClosed: false, isUploaded: false, second: 2);

        // Act
        for (var second = 3; second < 3 + ClientWatch.LooksUntilGone; second++)
        {
            Look(watch, seemsClosed: true, isUploaded: false, second);
        }

        // Assert
        await Assert.That(watch.IsGone).IsTrue();
        await Assert.That(watch.LeftAt).IsEqualTo(TimeSpan.FromSeconds(3));
    }

    private static void Look(ClientWatch watch, bool seemsClosed, bool isUploaded, int second)
    {
        watch.Look(seemsClosed, isUploaded, TimeSpan.FromSeconds(second));
    }
}
