using System.ComponentModel;
using Overture.Desktop.Settings;

namespace Overture.Desktop.Updates;

/// <summary>
/// Keeps an installed copy up to date: checks for a new release when asked and, unless turned off, a little after
/// start and every few hours, downloads it in the background, and installs it when the app quits or restarts.
/// </summary>
internal sealed class UpdatesViewModel : INotifyPropertyChanged
{
    /// <summary>How long after start the first automatic check waits, so it doesn't slow the start.</summary>
    public static readonly TimeSpan FirstCheckDelay = TimeSpan.FromSeconds(10);

    /// <summary>How often automatic checks run while the app stays open.</summary>
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(4);

    private readonly SettingsStore _store;
    private readonly IAppUpdates? _updates;
    private readonly ILogger _logger;
    private bool _bannerDismissed;

    /// <param name="updates">Null when this copy can't update itself.</param>
    /// <param name="restart">Closes the app so <see cref="InstallAfterExit"/> installs the ready version and starts it.</param>
    public UpdatesViewModel(SettingsStore store, IAppUpdates? updates, Action restart, ILogger logger)
    {
        _store = store;
        _updates = updates;
        _logger = logger;
        CheckNow = new UiCommand(() => CheckAsync(CancellationToken.None).Forget(logger));
        Restart = new UiCommand(restart);
        Dismiss = new UiCommand(() =>
        {
            _bannerDismissed = true;
            Notify(nameof(IsBannerVisible));
        });

        // An update downloaded in an earlier run that didn't get installed, such as when the system shut down.
        ReadyVersion = updates?.ReadyVersion;
        StatusText = updates switch
        {
            null => "This copy wasn't installed with Overture's installer, so it doesn't update itself.",
            _ when ReadyVersion is not null => ReadyText,
            _ => $"Overture {updates.InstalledVersion} is installed.",
        };
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public UiCommand CheckNow { get; }

    public UiCommand Restart { get; }

    /// <summary>Hides the banner; the ready version still installs when the app quits.</summary>
    public UiCommand Dismiss { get; }

    /// <summary>Whether this copy can update itself, which only installed copies can.</summary>
    public bool CanUpdate => _updates is not null;

    public bool CheckAutomatically
    {
        get => _store.Current.CheckForUpdates;
        set
        {
            if (value != CheckAutomatically)
            {
                _store.Update(settings => settings with { CheckForUpdates = value });
                Notify(nameof(CheckAutomatically));
            }
        }
    }

    public bool IsBusy { get; private set; }

    public bool CanCheckNow => CanUpdate && !IsBusy && !IsReady;

    public string StatusText { get; private set; }

    /// <summary>The version downloaded and waiting to be installed, or null when there is none.</summary>
    public string? ReadyVersion { get; private set; }

    public bool IsReady => ReadyVersion is not null;

    public bool IsBannerVisible => IsReady && !_bannerDismissed;

    public string BannerText => $"Overture {ReadyVersion} is ready. It installs when you quit; restarting now clears this session's captures.";

    private string ReadyText => $"Overture {ReadyVersion} is ready. It installs when you quit Overture, or restart now to update.";

    /// <summary>Checks a little after start and then every <paramref name="interval"/>, unless automatic checks are off.</summary>
    public async Task RunAsync(TimeSpan firstDelay, TimeSpan interval, CancellationToken cancellationToken)
    {
        if (_updates is null)
        {
            return;
        }

        await Task.Delay(firstDelay, cancellationToken);
        while (!IsReady)
        {
            if (CheckAutomatically)
            {
                await CheckAsync(cancellationToken);
            }

            await Task.Delay(interval, cancellationToken);
        }
    }

    /// <summary>Looks for a new release and downloads it. Failing, such as offline, only says so; nothing else changes.</summary>
    public async Task CheckAsync(CancellationToken cancellationToken)
    {
        if (_updates is null || IsBusy || IsReady)
        {
            return;
        }

        IsBusy = true;
        SetStatus("Checking for updates…");
        try
        {
            if (await _updates.FindAsync(cancellationToken) is not { } found)
            {
                SetStatus($"Overture {_updates.InstalledVersion} is the latest version.");
                return;
            }

            SetStatus($"Downloading Overture {found}…");
            await _updates.DownloadAsync(cancellationToken);
            ReadyVersion = _updates.ReadyVersion ?? found;
            DesktopLog.UpdateDownloaded(_logger, ReadyVersion);
            SetStatus(ReadyText);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Offline, GitHub unreachable or rate-limited, or no releases published yet: the next check tries again.
            DesktopLog.UpdateCheckFailed(_logger, exception.GetType().FullName);
            SetStatus("Couldn't check for updates. Overture tries again later; the log has details.");
        }
        finally
        {
            IsBusy = false;
            Notify(string.Empty);
        }
    }

    /// <summary>Installs the ready version once the app has exited, and starts it again when <paramref name="restart"/>.</summary>
    public void InstallAfterExit(bool restart)
    {
        if (_updates is null || ReadyVersion is null)
        {
            return;
        }

        try
        {
            DesktopLog.InstallingUpdate(_logger, ReadyVersion, restart);
            _updates.InstallAfterExit(restart);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            // The download stays, so the next run offers it again.
            DesktopLog.UpdateInstallFailed(_logger, exception.GetType().FullName);
        }
    }

    private void SetStatus(string text)
    {
        StatusText = text;
        Notify(string.Empty);
    }

    private void Notify(string property)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
}
