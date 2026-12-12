using Overture.Proxy.Tunnels;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class InspectionPolicyTests
{
    [Test]
    public async Task NormalizeHosts_MixedCaseSpacingAndDuplicates_ReturnsDistinctLowercaseHosts()
    {
        // Arrange
        string[] hosts = [" API.Example.com ", "api.example.com.", "", "  ", "*.Test"];

        // Act
        var normalized = InspectionPolicy.NormalizeHosts(hosts);

        // Assert
        await Assert.That(normalized).IsEquivalentTo(new[] { "api.example.com", "*.test" });
    }

    [Test]
    [Arguments("api.example.com")]
    [Arguments("deep.api.example.com")]
    [Arguments("API.EXAMPLE.COM.")]
    public async Task IsExcluded_SubdomainOfWildcardPattern_ReturnsTrue(string host)
    {
        // Arrange
        string[] patterns = ["*.example.com"];

        // Act
        var excluded = InspectionPolicy.IsExcluded(patterns, host);

        // Assert
        await Assert.That(excluded).IsTrue();
    }

    [Test]
    [Arguments("example.com")]
    [Arguments("badexample.com")]
    [Arguments("example.com.evil.test")]
    public async Task IsExcluded_HostOutsideWildcardPattern_ReturnsFalse(string host)
    {
        // Arrange
        string[] patterns = ["*.example.com"];

        // Act
        var excluded = InspectionPolicy.IsExcluded(patterns, host);

        // Assert
        await Assert.That(excluded).IsFalse();
    }

    [Test]
    [Arguments("other.test", true)]
    [Arguments("sub.other.test", false)]
    public async Task IsExcluded_ExactPattern_MatchesOnlyThatHost(string host, bool expected)
    {
        // Arrange
        string[] patterns = ["other.test"];

        // Act
        var excluded = InspectionPolicy.IsExcluded(patterns, host);

        // Assert
        await Assert.That(excluded).IsEqualTo(expected);
    }
}
