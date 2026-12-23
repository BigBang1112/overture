using Velopack;
using Velopack.Locators;
using Velopack.Sources;

namespace Overture.Desktop.Updates;

/// <summary>Updates an installed copy from the releases published on Overture's GitHub repository.</summary>
internal sealed class GitHubUpdates : IAppUpdates
{
    private const string Repository = "https://github.com/BigBang1112/overture";

    private readonly UpdateManager _manager;
    private UpdateInfo? _found;

    private GitHubUpdates(UpdateManager manager)
    {
        _manager = manager;
    }

    public string InstalledVersion => _manager.CurrentVersion?.ToString() ?? string.Empty;

    public string? ReadyVersion => _manager.UpdatePendingRestart?.Version.ToString();

    /// <summary>
    /// Returns the updates of this copy, or null when it can't update itself: when it wasn't installed by Overture's
    /// installer, such as a development build, or when the app didn't start through <c>Program.Main</c>, as in tests.
    /// </summary>
    public static GitHubUpdates? ForThisCopy()
    {
        // Program.Main sets up where Velopack finds the installed app; without that it throws.
        if (!VelopackLocator.IsCurrentSet)
        {
            return null;
        }

        // The channel defaults to the one this copy was packed for, so a copy only updates to releases for its own
        // system and processor. Pre-releases are left out.
        var manager = new UpdateManager(new GithubSource(Repository, accessToken: null, prerelease: false));
        return manager.IsInstalled ? new GitHubUpdates(manager) : null;
    }

    public async Task<string?> FindAsync(CancellationToken cancellationToken)
    {
        _found = await _manager.CheckForUpdatesAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        return _found?.TargetFullRelease.Version.ToString();
    }

    public Task DownloadAsync(CancellationToken cancellationToken)
    {
        // Velopack downloads the changes from the installed version when the release has them, else the whole package.
        return _found is not null ? _manager.DownloadUpdatesAsync(_found, progress: null, cancellationToken) : Task.CompletedTask;
    }

    public void InstallAfterExit(bool restart)
    {
        var ready = _manager.UpdatePendingRestart;
        if (ready is not null)
        {
            // On a restart the installer may show its progress; installing on quit stays out of sight.
            _manager.WaitExitThenApplyUpdates(ready, silent: !restart, restart, []);
        }
    }
}
