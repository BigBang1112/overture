using Microsoft.Extensions.Logging.Abstractions;
using Overture.Contracts.Ipc.Commands;
using Overture.Contracts.Throttling;
using Overture.Proxy.Throttling;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class ThrottlePolicyTests
{
    private static readonly NetworkLimits Slow = new(2_000, 400, 400);
    private static readonly NetworkLimits Slower = new(5_000, 100, 100);

    [Test]
    public async Task For_NothingConfigured_ReturnsFullSpeed()
    {
        // Arrange
        var policy = new ThrottlePolicy(NullLogger.Instance);

        // Act
        var throttle = policy.For("api.example.com");

        // Assert
        await Assert.That(throttle).IsNull();
    }

    [Test]
    public async Task For_HostWithoutRule_ReturnsLimitsForAllHosts()
    {
        // Arrange
        var policy = Configure(Slow, new HostLimits("api.example.com", Slower));

        // Act
        var throttle = policy.For("www.example.com");

        // Assert
        await Assert.That(throttle!.Captured).IsEqualTo(new Contracts.Captures.CapturedThrottle(null, Slow));
    }

    [Test]
    [Arguments("cdn.example.com")]
    [Arguments("CDN.Example.com.")]
    public async Task For_HostMatchingPattern_ReturnsTheFirstMatchingRule(string host)
    {
        // Arrange
        var policy = Configure(Slow, new HostLimits(" *.Example.com ", Slower), new HostLimits("cdn.example.com", Slow));

        // Act
        var throttle = policy.For(host);

        // Assert
        await Assert.That(throttle!.Captured).IsEqualTo(new Contracts.Captures.CapturedThrottle("*.example.com", Slower));
    }

    [Test]
    public async Task For_HostRuleWithoutLimits_ReturnsFullSpeed()
    {
        // Arrange
        var policy = Configure(Slow, new HostLimits("localhost", NetworkLimits.None));

        // Act
        var throttle = policy.For("localhost");

        // Assert
        await Assert.That(throttle).IsNull();
    }

    [Test]
    public async Task Configure_InvalidLimits_IgnoresThem()
    {
        // Arrange
        var invalid = new NetworkLimits(-1, 0, 0);

        // Act
        var policy = Configure(invalid, new HostLimits("api.example.com", invalid));

        // Assert
        await Assert.That(policy.For("api.example.com")).IsNull();
    }

    private static ThrottlePolicy Configure(NetworkLimits allHosts, params HostLimits[] hosts)
    {
        var policy = new ThrottlePolicy(NullLogger.Instance);
        policy.Configure(new ConfigureThrottling(allHosts, hosts));
        return policy;
    }
}
