using System.Net.Security;
using Overture.Proxy.Tunnels;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class UpstreamTrustTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Validate_CertificateForAnotherHost_IsAcceptedOnlyIfAllowed(bool allowInvalid)
    {
        // Arrange
        using var certificate = TestCertificate.CreateUntrusted();
        const SslPolicyErrors errors =
            SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateChainErrors;

        // Act
        var accepted = UpstreamTrust.Validate("game.test", allowInvalid, certificate, null, errors, out var problem);

        // Assert
        await Assert.That(accepted).IsEqualTo(allowInvalid);
        await Assert.That(problem).StartsWith("The server's certificate is not valid for game.test.");
    }

    [Test]
    public async Task Validate_NoCertificateFromAllowedHost_IsRejected()
    {
        // Act
        var accepted = UpstreamTrust.Validate(
            "game.test", allowInvalid: true, null, null, SslPolicyErrors.RemoteCertificateNotAvailable, out var problem);

        // Assert
        await Assert.That(accepted).IsFalse();
        await Assert.That(problem).IsEqualTo("The server did not send a certificate.");
    }
}
