using Microsoft.Extensions.Logging.Abstractions;
using Overture.Contracts.Ipc.Events;
using Overture.Desktop.Inspection;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

/// <summary>
/// Checks the read-only side of the system trust store. Adding and removing trust changes the user's real store and
/// shows a system prompt, so tests use <see cref="FakeCertificateTrust"/> for those.
/// </summary>
[IntegrationTest]
public sealed class SystemCertificateTrustTests
{
    [Test]
    public async Task AuthorityTheSystemDoesNotTrustIsReportedUntrusted(CancellationToken cancellationToken)
    {
        var path = Path.Combine(TestEnvironment.CreateDataDirectory(), "root.pem");
        await File.WriteAllTextAsync(path, TestCertificate.Root.ExportCertificatePem(), cancellationToken);
        var trust = new SystemCertificateTrust(NullLogger.Instance);

        await Assert.That(await trust.IsTrustedAsync(Describe(path, TestCertificate.Root.Thumbprint), cancellationToken)).IsFalse();
    }

    [Test]
    public async Task MissingOrReplacedCertificateFilesAreNotTrusted(CancellationToken cancellationToken)
    {
        var directory = TestEnvironment.CreateDataDirectory();
        var path = Path.Combine(directory, "root.pem");
        await File.WriteAllTextAsync(path, TestCertificate.Root.ExportCertificatePem(), cancellationToken);
        var trust = new SystemCertificateTrust(NullLogger.Instance);

        // The file no longer holds the authority the proxy reported, so nothing about it is trusted or changed.
        var replaced = Describe(path, new string('0', 40));
        await Assert.That(await trust.IsTrustedAsync(replaced, cancellationToken)).IsFalse();
        await Assert.That(await trust.TrustAsync(replaced, cancellationToken)).IsFalse();
        await Assert.That(await trust.RemoveTrustAsync(replaced, cancellationToken)).IsFalse();

        var missing = Describe(Path.Combine(directory, "missing.pem"), TestCertificate.Root.Thumbprint);
        await Assert.That(await trust.IsTrustedAsync(missing, cancellationToken)).IsFalse();
    }

    private static CertificateAuthorityInfo Describe(string path, string thumbprint)
    {
        return new CertificateAuthorityInfo(path, TestCertificate.Root.Subject, thumbprint, string.Empty, DateTimeOffset.UtcNow.AddDays(1));
    }
}
