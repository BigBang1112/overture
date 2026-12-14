using Microsoft.Extensions.Logging.Abstractions;
using Overture.Contracts.Ipc.Commands;
using Overture.Contracts.Throttling;
using Overture.Desktop.Proxy;
using Overture.Desktop.Settings;
using Overture.Desktop.Throttling;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class ThrottlingViewModelTests
{
    [Test]
    public async Task SetEnabled_NoLimits_StaysOffAndAsksForALimit()
    {
        // Arrange
        var (view, sent, _) = Create();

        // Act
        view.SetEnabled(true);

        // Assert
        await Assert.That(view.IsEnabled).IsFalse();
        await Assert.That(view.HasError).IsTrue();
        await Assert.That(view.Message).IsEqualTo("Choose a preset or set a limit first.");
        await Assert.That(sent).IsEmpty();
    }

    [Test]
    public async Task Use_Preset_TurnsOnWithItsLimitsForAllHosts()
    {
        // Arrange
        var (view, sent, settings) = Create();
        view.HostsText = "localhost";

        // Act
        view.Presets.Single(preset => preset.Name == "Slow 3G").Use.Execute(null);

        // Assert
        var limits = new NetworkLimits(2_000, 400, 400);
        await Assert.That(view.IsEnabled).IsTrue();
        await Assert.That(view.LatencyText).IsEqualTo("2000");
        await Assert.That(settings.Current.ThrottleAllHosts).IsEqualTo(limits);
        var command = (ConfigureThrottling)sent.Single();
        await Assert.That(command.AllHosts).IsEqualTo(limits);
        await Assert.That(command.Hosts).IsEquivalentTo([new HostLimits("localhost", NetworkLimits.None)]);
        await Assert.That(view.StatusText)
            .IsEqualTo("On. All hosts: 2,000 ms latency · 400 kbit/s down · 400 kbit/s up; 1 host has its own limits.");
    }

    [Test]
    public async Task SetEnabled_Off_SendsNoLimitsAndKeepsThem()
    {
        // Arrange
        var (view, sent, settings) = Create();
        view.DownloadText = "800";
        view.SetEnabled(true);

        // Act
        view.SetEnabled(false);

        // Assert
        await Assert.That(sent[^1]).IsEqualTo(ConfigureThrottling.Off);
        await Assert.That(settings.Current.ThrottleAllHosts).IsEqualTo(new NetworkLimits(0, 800, 0));
        await Assert.That(view.StatusText).IsEqualTo("Off. Traffic goes through at full speed.");
    }

    [Test]
    public async Task Apply_InvalidLatency_KeepsTheSavedLimits()
    {
        // Arrange
        var (view, sent, settings) = Create();
        view.UploadText = "100";
        view.SetEnabled(true);
        view.LatencyText = "soon";

        // Act
        view.Apply();

        // Assert
        await Assert.That(view.Message).IsEqualTo("Latency must be a whole number of milliseconds, up to 300,000.");
        await Assert.That(settings.Current.ThrottleAllHosts).IsEqualTo(new NetworkLimits(0, 0, 100));
        await Assert.That(sent.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Constructor_SavedLimits_ShowsThemButStartsOff()
    {
        // Arrange
        var settings = CreateSettings();
        settings.Update(current => current with
        {
            ThrottleAllHosts = new NetworkLimits(560, 1_600, 750),
            ThrottledHosts = [new HostLimits("api.example.com", new NetworkLimits(0, 200, 0))]
        });

        // Act
        var view = new ThrottlingViewModel(settings, new ProxyConnection(), () => { }, NullLogger.Instance);

        // Assert
        await Assert.That(view.IsEnabled).IsFalse();
        await Assert.That(view.LatencyText).IsEqualTo("560");
        await Assert.That(view.UploadText).IsEqualTo("750");
        await Assert.That(view.HostsText).IsEqualTo("api.example.com down=200");
    }

    private static (ThrottlingViewModel View, List<ProxyCommand> Sent, SettingsStore Settings) Create()
    {
        var settings = CreateSettings();
        var connection = new ProxyConnection();
        var view = new ThrottlingViewModel(settings, connection, () => { }, NullLogger.Instance);
        var sent = new List<ProxyCommand>();
        connection.Attach((command, _) =>
        {
            sent.Add(command);
            return Task.CompletedTask;
        }, CancellationToken.None);
        return (view, sent, settings);
    }

    private static SettingsStore CreateSettings()
    {
        var file = Path.Combine(TestEnvironment.Root, "throttling", Guid.NewGuid().ToString("N"), "settings.json");
        return new SettingsStore(NullLogger.Instance, file);
    }
}
