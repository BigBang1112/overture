using Overture.Contracts;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class ProxyPortTests
{
    [Test]
    public async Task TryParseArguments_NoPortOption_ReturnsDefaultPort()
    {
        // Arrange
        string[] arguments = [];

        // Act
        var valid = ProxyPort.TryParseArguments(arguments, out var port);

        // Assert
        await Assert.That(valid).IsTrue();
        await Assert.That(port).IsEqualTo(ProxyPort.Default);
    }

    [Test]
    [Arguments("9100", 9100)]
    [Arguments("65535", 65535)]
    [Arguments("0", 0)]
    public async Task TryParseArguments_PortInRange_ReturnsThatPort(string value, int expected)
    {
        // Arrange
        string[] arguments = [ProxyPort.Option, value];

        // Act
        var valid = ProxyPort.TryParseArguments(arguments, out var port);

        // Assert
        await Assert.That(valid).IsTrue();
        await Assert.That(port).IsEqualTo(expected);
    }

    [Test]
    [Arguments("70000")]
    [Arguments("-1")]
    [Arguments("eighty")]
    public async Task TryParseArguments_PortOutOfRangeOrNotANumber_ReturnsFalse(string value)
    {
        // Arrange
        string[] arguments = [ProxyPort.Option, value];

        // Act
        var valid = ProxyPort.TryParseArguments(arguments, out _);

        // Assert
        await Assert.That(valid).IsFalse();
    }

    [Test]
    public async Task TryParseArguments_OptionWithoutValue_ReturnsFalse()
    {
        // Arrange
        string[] arguments = [ProxyPort.Option];

        // Act
        var valid = ProxyPort.TryParseArguments(arguments, out _);

        // Assert
        await Assert.That(valid).IsFalse();
    }

    [Test]
    [Arguments(1, true)]
    [Arguments(65535, true)]
    [Arguments(0, false)]
    [Arguments(65536, false)]
    public async Task IsValid_Port_AcceptsOnlyListenablePorts(int port, bool expected)
    {
        // Act
        var valid = ProxyPort.IsValid(port);

        // Assert
        await Assert.That(valid).IsEqualTo(expected);
    }
}
