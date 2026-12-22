using System.Text.Json;
using Overture.Contracts;
using Overture.Contracts.Captures;
using Overture.Desktop.Settings;

namespace Overture.Desktop.Capture;

/// <summary>
/// Keeps captures from one run of the desktop to the next, if the user wants that. While the setting is on, every
/// exchange that ends is saved next to its bodies; the next run brings the saved ones back. Clearing the list deletes
/// them, and so does closing the desktop with the setting off. Use it on the UI thread.
/// </summary>
internal sealed class CaptureHistory
{
    public const string SaveFailed = "Overture couldn't save captures to disk, so some may be missing the next time it starts.";

    private readonly CaptureStore _store;
    private readonly CaptureStorage _storage;
    private readonly SettingsStore _settings;
    private readonly ILogger _logger;
    private readonly Action<string> _notify;
    private IReadOnlyList<string> _savedFolders;
    private CaptureIndex? _index;
    private long _restoredThrough;
    private bool _failed;

    /// <param name="notify">Shows the user why captures aren't being saved.</param>
    public CaptureHistory(
        CaptureStore store, CaptureStorage storage, SettingsStore settings, ILogger logger, Action<string> notify)
    {
        _store = store;
        _storage = storage;
        _settings = settings;
        _logger = logger;
        _notify = notify;
        // Shown even if the setting was lost, so that nothing stays on disk without the user seeing it and clearing
        // the list deletes it.
        _savedFolders = storage.SavedFolders;
        store.Added += (_, capture) => Save(capture);
        store.Updated += (_, capture) => Save(capture);
        store.Cleared += (_, _) => OnCleared();
        settings.Changed += (_, _) => Follow();
        Follow();
    }

    /// <summary>Brings back the captures of earlier runs. Call it once, before the first proxy run numbers its own.</summary>
    public async Task RestoreAsync(CancellationToken cancellationToken)
    {
        if (_savedFolders.Count == 0)
        {
            return;
        }

        try
        {
            var folders = _savedFolders;
            var captures = await Task.Run(() => Load(folders, cancellationToken), cancellationToken);
            _store.Restore(captures);
            _restoredThrough = captures.Count == 0 ? 0 : captures[^1].Id;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The desktop is closing. The captures stay saved.
        }
    }

    /// <summary>
    /// Leaves the captures for the next run, or deletes them all. Call it after the proxy has exited, so that no body
    /// file is still being written.
    /// </summary>
    public void Close()
    {
        var saves = _index is not null;
        _index?.Dispose();
        _index = null;
        if (!saves)
        {
            _storage.Dispose();
            if (_settings.Current.KeepCaptures is false)
            {
                DeleteSaved();
            }

            return;
        }

        var captures = OwnFinished().ToArray();
        if (captures.Length == 0)
        {
            _storage.Dispose();
            return;
        }

        // Bodies of cleared requests can still have been in use when the list was cleared.
        CaptureStorage.DeleteUnlisted(_storage.Root, captures);
        _storage.Keep();
    }

    private void Follow()
    {
        if (_settings.Current.KeepCaptures is true == _index is not null)
        {
            return;
        }

        if (_index is null)
        {
            _failed = false;
            StartIndex();
        }
        else
        {
            StopIndex();
        }
    }

    /// <summary>Starts the list with the exchanges this run has captured so far.</summary>
    private void StartIndex()
    {
        try
        {
            _storage.EnsureRoot();
            _index = CaptureIndex.Create(_storage.Root);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Fail(exception);
            return;
        }

        foreach (var capture in OwnFinished())
        {
            Save(capture);
        }
    }

    private void StopIndex()
    {
        _index?.Dispose();
        _index = null;
        try
        {
            File.Delete(Path.Combine(_storage.Root, CaptureIndex.FileName));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The folder goes when the desktop closes.
            DesktopLog.CaptureHistoryFailed(_logger, exception.GetType().FullName);
        }
    }

    private void Save(CapturedExchange capture)
    {
        if (_index is null || capture.State == CaptureState.InProgress)
        {
            return;
        }

        try
        {
            _index.Append(capture);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Fail(exception);
        }
    }

    private void OnCleared()
    {
        DeleteSaved();
        if (_index is not null)
        {
            StopIndex();
            StartIndex();
        }
    }

    /// <summary>Deletes what earlier runs saved. The lists go at once, so nothing cleared can come back.</summary>
    private void DeleteSaved()
    {
        var folders = _savedFolders;
        _savedFolders = [];
        foreach (var folder in folders)
        {
            try
            {
                File.Delete(Path.Combine(folder, CaptureIndex.FileName));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                DesktopLog.CaptureHistoryFailed(_logger, exception.GetType().FullName);
            }

            // What is still in use, such as a body the inspector shows, goes at the next start.
            CaptureFolder.TryDelete(folder);
        }
    }

    private IEnumerable<CapturedExchange> OwnFinished()
    {
        return _store.Captures.Where(capture => capture.Id > _restoredThrough && capture.State != CaptureState.InProgress);
    }

    private void Fail(Exception exception)
    {
        DesktopLog.CaptureHistoryFailed(_logger, exception.GetType().FullName);
        if (!_failed)
        {
            _failed = true;
            _notify(SaveFailed);
        }
    }

    /// <summary>Reads every folder's captures, oldest first, with ids that keep rising from one folder to the next.</summary>
    private List<CapturedExchange> Load(IReadOnlyList<string> folders, CancellationToken cancellationToken)
    {
        var runs = new List<IReadOnlyList<CapturedExchange>>();
        foreach (var folder in folders)
        {
            try
            {
                var captures = CaptureIndex.Read(folder, out var skipped, cancellationToken);
                if (skipped > 0)
                {
                    // Their bodies stay: a newer Overture may be able to read what this one can't.
                    DesktopLog.SavedCapturesSkipped(_logger, skipped);
                }
                else
                {
                    CaptureStorage.DeleteUnlisted(folder, captures);
                }

                if (captures.Count > 0)
                {
                    runs.Add(captures);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                DesktopLog.CaptureHistoryFailed(_logger, exception.GetType().FullName);
            }
        }

        var all = new List<CapturedExchange>();
        var last = 0L;
        foreach (var capture in runs.OrderBy(run => run[0].StartedAt).SelectMany(run => run))
        {
            // Ids already rise from run to run, unless a run started without the earlier ones.
            last = Math.Max(capture.Id, last + 1);
            all.Add(capture with { Id = last });
        }

        return all;
    }
}
