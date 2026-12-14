using Overture.Contracts.Throttling;
using Overture.Desktop.Throttling;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class HostLimitsTextTests
{
    [Test]
    public async Task Parse_HostsWithLimits_ReturnsEachInOrder()
    {
        // Arrange
        const string text = "API.example.com. latency=2000 down=400\r\n\n  *.cdn.test   UP=1,000\nlocalhost\n";

        // Act
        var rules = HostLimitsText.Parse(text, out var error);

        // Assert
        await Assert.That(error).IsNull();
        await Assert.That(rules!).IsEquivalentTo(
        [
            new HostLimits("api.example.com", new NetworkLimits(2_000, 400, 0)),
            new HostLimits("*.cdn.test", new NetworkLimits(0, 0, 1_000)),
            new HostLimits("localhost", NetworkLimits.None)
        ]);
    }

    [Test]
    [Arguments("api.example.com\nhttp://x/ down=1", "Line 2: “http://x/” is not a host name or *.domain pattern.")]
    [Arguments("api.example.com speed=5", "Line 1: “speed=5” is not latency=, down=, or up=.")]
    [Arguments("api.example.com latency=-5", "Line 1: latency must be a whole number of milliseconds, up to 300,000.")]
    [Arguments("api.example.com down=fast", "Line 1: down must be a whole number of kbit/s, up to 10,000,000.")]
    public async Task Parse_InvalidLine_ExplainsTheFirstProblem(string text, string expected)
    {
        // Arrange
        var input = text;

        // Act
        var rules = HostLimitsText.Parse(input, out var error);

        // Assert
        await Assert.That(rules).IsNull();
        await Assert.That(error).IsEqualTo(expected);
    }

    [Test]
    public async Task Format_ParsedRules_ReadsBackTheSame()
    {
        // Arrange
        HostLimits[] rules =
        [
            new("api.example.com", new NetworkLimits(2_000, 400, 100)),
            new("localhost", NetworkLimits.None)
        ];

        // Act
        var text = HostLimitsText.Format(rules);

        // Assert
        await Assert.That(text).IsEqualTo("api.example.com latency=2000 down=400 up=100\nlocalhost");
        await Assert.That(HostLimitsText.Parse(text, out _)!).IsEquivalentTo(rules);
    }
}
