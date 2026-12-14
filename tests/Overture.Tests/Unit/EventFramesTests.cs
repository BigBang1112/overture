using Overture.Contracts.Captures;
using Overture.Contracts.Ipc;
using Overture.Contracts.Ipc.Events;
using Overture.Contracts.Rules;
using Overture.Proxy.Capture;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class EventFramesTests
{
    private static readonly string Huge = new('a', ProxyFraming.MaxFrameSize);

    [Test]
    public async Task Serialize_CaptureWithinLimit_KeepsEverything()
    {
        // Arrange
        var capture = Capture() with { RequestHeaders = [new CapturedHeader("X-Small", "value")] };

        // Act
        var sent = await ReadAsync(EventFrames.Serialize(capture));

        // Assert
        await Assert.That(sent.RequestHeaders).IsEquivalentTo(capture.RequestHeaders);
        await Assert.That(sent.DetailsOmitted).IsFalse();
    }

    [Test]
    public async Task Serialize_CaptureWithOversizedHeaders_OmitsHeadersAndKeepsRuleRuns()
    {
        // Arrange
        var capture = Capture() with
        {
            ResponseHeaders = [new CapturedHeader("X-Huge", Huge)],
            RequestRule = Run("small error")
        };

        // Act
        var sent = await ReadAsync(EventFrames.Serialize(capture));

        // Assert
        await Assert.That(sent.ResponseHeaders).IsEmpty();
        await Assert.That(sent.DetailsOmitted).IsTrue();
        await Assert.That(sent.RequestRule?.Error).IsEqualTo("small error");
    }

    [Test]
    public async Task Serialize_CaptureWithOversizedRuleRuns_OmitsRuleRuns()
    {
        // Arrange
        var capture = Capture() with { RequestRule = Run(Huge), ResponseRule = Run("small error") };

        // Act
        var sent = await ReadAsync(EventFrames.Serialize(capture));

        // Assert
        await Assert.That(sent.RequestRule).IsNull();
        await Assert.That(sent.ResponseRule).IsNull();
        await Assert.That(sent.DetailsOmitted).IsTrue();
        await Assert.That(sent.Url).IsEqualTo(capture.Url);
    }

    [Test]
    public async Task Serialize_OversizedEventOtherThanCapture_ReturnsNull()
    {
        // Arrange
        var changed = new RulesChanged(false, null, 1, [], Huge);

        // Act
        var payload = EventFrames.Serialize(changed);

        // Assert
        await Assert.That(payload).IsNull();
    }

    /// <summary>Reads the payload back the way the desktop does.</summary>
    private static async Task<CapturedExchange> ReadAsync(byte[]? payload)
    {
        using var frame = new MemoryStream();
        await ProxyFraming.WritePayloadAsync(frame, payload!, CancellationToken.None);
        frame.Position = 0;
        return (CapturedExchange)(await ProxyFraming.ReadEventAsync(frame, CancellationToken.None))!;
    }

    private static CapturedRuleRun Run(string error)
    {
        return new CapturedRuleRun(1, RuleOutcome.Failed, [], error);
    }

    private static CapturedExchange Capture()
    {
        return new CapturedExchange
        {
            Id = 1,
            Kind = CaptureKind.Http,
            State = CaptureState.Completed,
            StartedAt = DateTimeOffset.UnixEpoch,
            Method = "GET",
            Url = "https://api.example.com/items",
            StatusCode = 200
        };
    }
}
