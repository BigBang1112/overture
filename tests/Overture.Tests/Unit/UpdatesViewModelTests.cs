using Microsoft.Extensions.Logging.Abstractions;
using Overture.Desktop.Settings;
using Overture.Desktop.Updates;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class UpdatesViewModelTests
{
    [Test]
    public async Task CheckAsync_NewerRelease_DownloadsItAndShowsTheBanner()
    {
        // Arrange
        var updates = new FakeAppUpdates(latest: "0.2.0");
        var model = Create(updates);

        // Act
        await model.CheckAsync(CancellationToken.None);

        // Assert
        await Assert.That(model.ReadyVersion).IsEqualTo("0.2.0");
        await Assert.That(model.IsBannerVisible).IsTrue();
        await Assert.That(model.CanCheckNow).IsFalse();
        await Assert.That(model.StatusText).Contains("0.2.0 is ready");
    }

    [Test]
    public async Task CheckAsync_NoNewerRelease_SaysTheInstalledVersionIsLatest()
    {
        // Arrange
        var model = Create(new FakeAppUpdates());

        // Act
        await model.CheckAsync(CancellationToken.None);

        // Assert
        await Assert.That(model.IsReady).IsFalse();
        await Assert.That(model.CanCheckNow).IsTrue();
        await Assert.That(model.StatusText).IsEqualTo("Overture 0.1.0 is the latest version.");
    }

    [Test]
    public async Task CheckAsync_FeedUnreachable_SaysSoAndCanCheckAgain()
    {
        // Arrange
        var updates = new FakeAppUpdates(latest: "0.2.0") { FindFailure = new HttpRequestException("offline") };
        var model = Create(updates);

        // Act
        await model.CheckAsync(CancellationToken.None);

        // Assert
        await Assert.That(model.IsReady).IsFalse();
        await Assert.That(model.CanCheckNow).IsTrue();
        await Assert.That(model.StatusText).StartsWith("Couldn't check for updates.");
    }

    [Test]
    public async Task Constructor_UpdateDownloadedEarlier_IsReadyWithoutChecking()
    {
        // Arrange
        var updates = new FakeAppUpdates(readyVersion: "0.2.0");

        // Act
        var model = Create(updates);

        // Assert
        await Assert.That(model.ReadyVersion).IsEqualTo("0.2.0");
        await Assert.That(model.IsBannerVisible).IsTrue();
        await Assert.That(updates.Searches).IsEqualTo(0);
    }

    [Test]
    public async Task Constructor_NotInstalled_CannotCheckAndSaysWhy()
    {
        // Arrange
        // Act
        var model = Create(updates: null);
        await model.CheckAsync(CancellationToken.None);

        // Assert
        await Assert.That(model.CanUpdate).IsFalse();
        await Assert.That(model.CanCheckNow).IsFalse();
        await Assert.That(model.StatusText).Contains("installer");
    }

    [Test]
    public async Task RunAsync_AutomaticChecksOff_NeverSearches()
    {
        // Arrange
        var updates = new FakeAppUpdates(latest: "0.2.0");
        var model = Create(updates);
        model.CheckAutomatically = false;
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        // Act
        await Assert.That(() => model.RunAsync(TimeSpan.Zero, TimeSpan.FromMilliseconds(10), stop.Token))
            .Throws<OperationCanceledException>();

        // Assert
        await Assert.That(updates.Searches).IsEqualTo(0);
    }

    [Test]
    public async Task RunAsync_UpdateFound_StopsCheckingOnceReady()
    {
        // Arrange
        var updates = new FakeAppUpdates(latest: "0.2.0");
        var model = Create(updates);

        // Act
        await model.RunAsync(TimeSpan.Zero, TimeSpan.FromMilliseconds(10), CancellationToken.None);

        // Assert
        await Assert.That(updates.Searches).IsEqualTo(1);
        await Assert.That(model.IsReady).IsTrue();
    }

    [Test]
    public async Task Dismiss_UpdateReady_HidesTheBannerButStillInstallsOnExit()
    {
        // Arrange
        var updates = new FakeAppUpdates(readyVersion: "0.2.0");
        var model = Create(updates);

        // Act
        model.Dismiss.Execute(null);
        model.InstallAfterExit(restart: false);

        // Assert
        await Assert.That(model.IsBannerVisible).IsFalse();
        await Assert.That(updates.Installs).IsEquivalentTo([false]);
    }

    [Test]
    public async Task InstallAfterExit_NothingReady_LeavesTheInstallerAlone()
    {
        // Arrange
        var updates = new FakeAppUpdates();
        var model = Create(updates);

        // Act
        model.InstallAfterExit(restart: true);

        // Assert
        await Assert.That(updates.Installs).IsEmpty();
    }

    [Test]
    public async Task CheckAutomatically_Changed_IsSaved()
    {
        // Arrange
        var file = SettingsFile();
        var model = Create(new FakeAppUpdates(), file);

        // Act
        model.CheckAutomatically = false;

        // Assert
        await Assert.That(new SettingsStore(NullLogger.Instance, file).Current.CheckForUpdates).IsFalse();
    }

    private static UpdatesViewModel Create(IAppUpdates? updates, string? settingsFile = null)
    {
        var store = new SettingsStore(NullLogger.Instance, settingsFile ?? SettingsFile());
        return new UpdatesViewModel(store, updates, () => { }, NullLogger.Instance);
    }

    private static string SettingsFile()
    {
        return Path.Combine(TestEnvironment.Root, "updates", Guid.NewGuid().ToString("N"), "settings.json");
    }
}
