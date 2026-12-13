using Microsoft.Extensions.Logging.Abstractions;
using Overture.Contracts.Ipc.Events;
using Overture.Desktop.Inspection;
using Overture.Desktop.Settings;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class InspectionViewModelTests
{
    [Test]
    public async Task RepeatedReportsAboutTheSameCertificateKeepTheTrustCheck(CancellationToken cancellationToken)
    {
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
#pragma warning disable VSTHRD003 // The test deliberately controls when this fake trust check completes.
        var view = CreateView(new FakeCertificateTrust { CheckTrust = (_, _) => result.Task }, cancellationToken);
#pragma warning restore VSTHRD003
        var authority = CreateAuthority("first");
        var checking = view.ApplyAsync(new InspectionChanged(false, [], authority, null));

        await Assert.That(view.TrustText).IsEqualTo("Checking trust…");
        await Assert.That(view.CanCheckTrust).IsFalse();
        await view.ApplyAsync(new InspectionChanged(true, ["example.test"], authority with { }, null));
        result.SetResult(true);
        await checking.WaitAsync(cancellationToken);

        await Assert.That(view.IsTrusted).IsTrue();
        await Assert.That(view.TrustText).IsEqualTo("Trusted by this system");
        await Assert.That(view.CanCheckTrust).IsTrue();
    }

    [Test]
    public async Task ABlockedTrustCheckTimesOutAndCanBeRetried(CancellationToken cancellationToken)
    {
        var blocked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var checks = 0;
        var view = CreateView(new FakeCertificateTrust
        {
            CheckTrust = (_, _) => ++checks == 1 ? blocked.Task : Task.FromResult(true)
        }, cancellationToken);
        var checking = view.ApplyAsync(new InspectionChanged(false, [], CreateAuthority("first"), null));
        await checking.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);

        await Assert.That(view.IsTrusted).IsNull();
        await Assert.That(view.TrustText).Contains("Check again");
        await Assert.That(view.CanCheckTrust).IsTrue();

        await view.CheckTrustAsync();
        blocked.SetResult(false);
        await Assert.That(view.IsTrusted).IsTrue();
    }

    [Test]
    public async Task AReplacedCertificateDoesNotWaitForTheOldCheck(CancellationToken cancellationToken)
    {
        var obsolete = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = CreateAuthority("first");
        var view = CreateView(new FakeCertificateTrust
        {
            CheckTrust = (authority, _) => authority == first ? obsolete.Task : Task.FromResult(false)
        }, cancellationToken);
        var checking = view.ApplyAsync(new InspectionChanged(false, [], first, null));

        await view.ApplyAsync(new InspectionChanged(false, [], CreateAuthority("replacement"), null));
        await checking.WaitAsync(TimeSpan.FromSeconds(2), cancellationToken);
        obsolete.SetResult(true);

        await Assert.That(view.IsTrusted).IsFalse();
        await Assert.That(view.TrustText).IsEqualTo("Not trusted by this system");
    }

    private static InspectionViewModel CreateView(FakeCertificateTrust trust, CancellationToken cancellationToken)
    {
        var logger = NullLogger.Instance;
        var settings = Path.Combine(TestEnvironment.CreateDataDirectory(), "settings.json");
        var view = new InspectionViewModel(new SettingsStore(logger, settings), trust, logger);
        view.Connect((_, _) => Task.CompletedTask, cancellationToken);
        return view;
    }

    private static CertificateAuthorityInfo CreateAuthority(string name) =>
        new($"{name}.pem", "Overture Test Authority", name, name, DateTimeOffset.UnixEpoch);
}
