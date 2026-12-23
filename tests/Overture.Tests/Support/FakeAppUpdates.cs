using Overture.Desktop.Updates;

namespace Overture.Tests.Support;

/// <summary>Stands in for the release feed and installer, so tests never reach GitHub or replace the app.</summary>
internal sealed class FakeAppUpdates(string? latest = null, string? readyVersion = null) : IAppUpdates
{
    public string InstalledVersion => "0.1.0";

    public string? ReadyVersion { get; private set; } = readyVersion;

    /// <summary>Thrown by the next search, as when offline.</summary>
    public Exception? FindFailure { get; set; }

    public int Searches { get; private set; }

    /// <summary>The restart choice of each install request.</summary>
    public List<bool> Installs { get; } = [];

    public Task<string?> FindAsync(CancellationToken cancellationToken)
    {
        Searches++;
        return FindFailure is not null ? Task.FromException<string?>(FindFailure) : Task.FromResult(latest);
    }

    public Task DownloadAsync(CancellationToken cancellationToken)
    {
        ReadyVersion = latest;
        return Task.CompletedTask;
    }

    public void InstallAfterExit(bool restart)
    {
        Installs.Add(restart);
    }
}
