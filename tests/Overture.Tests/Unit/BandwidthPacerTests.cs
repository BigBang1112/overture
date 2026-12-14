using System.Diagnostics;
using Overture.Proxy.Throttling;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class BandwidthPacerTests
{
    // 8 kbit/s is 1,000 bytes a second.
    private const int Kbps = 8;

    [Test]
    public async Task Reserve_IdleLink_WaitsUntilTheBytesAreCarried()
    {
        // Arrange
        var pacer = new BandwidthPacer(Kbps);

        // Act
        var wait = pacer.Reserve(500, Seconds(100));

        // Assert
        await Assert.That(wait.TotalMilliseconds).IsEqualTo(500).Within(1);
    }

    [Test]
    public async Task Reserve_TwoWritesAtOnce_QueuesTheSecondBehindTheFirst()
    {
        // Arrange
        var pacer = new BandwidthPacer(Kbps);
        pacer.Reserve(500, Seconds(100));

        // Act
        var wait = pacer.Reserve(500, Seconds(100));

        // Assert
        await Assert.That(wait.TotalMilliseconds).IsEqualTo(1_000).Within(1);
    }

    [Test]
    public async Task Reserve_AfterTheLinkWasIdle_SavesNoCredit()
    {
        // Arrange
        var pacer = new BandwidthPacer(Kbps);
        pacer.Reserve(500, Seconds(100));

        // Act
        var wait = pacer.Reserve(500, Seconds(110));

        // Assert
        await Assert.That(wait.TotalMilliseconds).IsEqualTo(500).Within(1);
    }

    [Test]
    [Arguments(1, 256)]
    [Arguments(800, 5_000)]
    [Arguments(10_000_000, 64 * 1024)]
    public async Task ChunkSize_Rate_IsAboutFiftyMillisecondsOfData(int kbps, int expected)
    {
        // Arrange
        var pacer = new BandwidthPacer(kbps);

        // Act
        var chunk = pacer.ChunkSize;

        // Assert
        await Assert.That(chunk).IsEqualTo(expected);
    }

    private static long Seconds(int seconds)
    {
        return seconds * Stopwatch.Frequency;
    }
}
