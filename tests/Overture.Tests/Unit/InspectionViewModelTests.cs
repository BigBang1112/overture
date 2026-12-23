using Microsoft.Extensions.Logging.Abstractions;
using Overture.Contracts.Ipc.Events;
using Overture.Desktop.Inspection;
using Overture.Desktop.Proxy;
using Overture.Desktop.Settings;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class InspectionViewModelTests
{
    [Test]
    public async Task SaveInvalidCertificateHostsAsync_Wildcard_KeepsTheTextAndAsksForFullNames(CancellationToken cancellationToken)
    {
        // Arrange
        var view = CreateView(new FakeCertificateTrust(), cancellationToken);
        view.InvalidCertificateHostsText = "*.example.com";

        // Act
        await view.SaveInvalidCertificateHostsAsync();

        // Assert
        await Assert.That(view.Message).Contains("can't use wildcards");
        await Assert.That(view.InvalidCertificateHostsText).IsEqualTo("*.example.com");
    }

    [Test]
    public async Task ApplyAsync_SameCertificateReportedAgain_KeepsTheTrustCheck(CancellationToken cancellationToken)
    {
        // Arrange
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
#pragma warning disable VSTHRD003 // The test deliberately controls when this fake trust check completes.
        var view = CreateView(new FakeCertificateTrust { CheckTrust = (_, _) => result.Task }, cancellationToken);
#pragma warning restore VSTHRD003
        var authority = CreateAuthority("first");
        var checking = view.ApplyAsync(new InspectionChanged(false, [], [], authority, null));
        await Assert.That(view.TrustText).IsEqualTo("Checking trust…");
        await Assert.That(view.CanCheckTrust).IsFalse();

        // Act
        await view.ApplyAsync(new InspectionChanged(true, ["example.test"], [], authority with { }, null));
        result.SetResult(true);
        await checking.WaitAsync(cancellationToken);

        // Assert
        await Assert.That(view.IsTrusted).IsTrue();
        await Assert.That(view.TrustText).IsEqualTo("Trusted by this system");
        await Assert.That(view.CanCheckTrust).IsTrue();
    }

    [Test]
    public async Task ApplyAsync_TrustCheckBlocks_TimesOutAndOffersToCheckAgain(CancellationToken cancellationToken)
    {
        // Arrange
        var blocked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
#pragma warning disable VSTHRD003 // The test deliberately never completes this fake trust check.
        var view = CreateView(new FakeCertificateTrust { CheckTrust = (_, _) => blocked.Task }, cancellationToken);
#pragma warning restore VSTHRD003

        // Act
        await view.ApplyAsync(new InspectionChanged(false, [], [], CreateAuthority("first"), null))
            .WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);

        // Assert
        await Assert.That(view.IsTrusted).IsNull();
        await Assert.That(view.TrustText).Contains("Check again");
        await Assert.That(view.CanCheckTrust).IsTrue();
    }

    [Test]
    public async Task CheckTrustAsync_AfterACheckTimedOut_ReportsTheNewResult(CancellationToken cancellationToken)
    {
        // Arrange
        var blocked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var checks = 0;
        var view = CreateView(new FakeCertificateTrust
        {
            CheckTrust = (_, _) => ++checks == 1 ? blocked.Task : Task.FromResult(true)
        }, cancellationToken);
        await view.ApplyAsync(new InspectionChanged(false, [], [], CreateAuthority("first"), null))
            .WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);

        // Act
        await view.CheckTrustAsync();
        blocked.SetResult(false);

        // Assert
        await Assert.That(view.IsTrusted).IsTrue();
    }

    [Test]
    public async Task ApplyAsync_CertificateReplacedDuringCheck_DoesNotWaitForTheOldCheck(CancellationToken cancellationToken)
    {
        // Arrange
        var obsolete = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = CreateAuthority("first");
        var view = CreateView(new FakeCertificateTrust
        {
            CheckTrust = (authority, _) => authority == first ? obsolete.Task : Task.FromResult(false)
        }, cancellationToken);
        var checking = view.ApplyAsync(new InspectionChanged(false, [], [], first, null));

        // Act
        await view.ApplyAsync(new InspectionChanged(false, [], [], CreateAuthority("replacement"), null));
        await checking.WaitAsync(TimeSpan.FromSeconds(2), cancellationToken);
        obsolete.SetResult(true);

        // Assert
        await Assert.That(view.IsTrusted).IsFalse();
        await Assert.That(view.TrustText).IsEqualTo("Not trusted by this system");
    }

    private static InspectionViewModel CreateView(FakeCertificateTrust trust, CancellationToken cancellationToken)
    {
        var logger = NullLogger.Instance;
        var settings = Path.Combine(TestEnvironment.CreateDataDirectory(), "settings.json");
        var connection = new ProxyConnection();
        var view = new InspectionViewModel(new SettingsStore(logger, settings), trust, connection, logger);
        connection.Attach((_, _) => Task.CompletedTask, cancellationToken);
        return view;
    }

    private static CertificateAuthorityInfo CreateAuthority(string name) =>
        new($"{name}.pem", "Overture Test Authority", name, name, DateTimeOffset.UnixEpoch);
}
