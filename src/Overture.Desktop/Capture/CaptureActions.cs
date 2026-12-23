using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Overture.Contracts.Agents;
using Overture.Contracts.Captures;
using Overture.Desktop.Agents;
using Overture.Desktop.Proxy;
using Overture.Desktop.Resend;
using Overture.Desktop.Settings;
using Overture.Desktop.Sharing;
using Overture.Desktop.Views;

namespace Overture.Desktop.Capture;

/// <summary>
/// What the user can do with the selected requests: copy them, share them with agents, resend one, and export them
/// as HAR. Each action says what it did in the window's notice.
/// </summary>
internal sealed class CaptureActions
{
    private const string NotSent = "The proxy isn't running, so the request wasn't sent.";

    private readonly Window _window;
    private readonly MainViewModel _model;
    private readonly CaptureStore _captures;
    private readonly SettingsStore _settings;
    private readonly ProxySession _session;
    private readonly ProxyConnection _connection;
    private readonly ILogger _logger;
    private readonly CancellationToken _cancellationToken;
    private long _resends;

    /// <param name="window">Owns the actions' dialogs, and its clipboard and storage are used.</param>
    /// <param name="cancellationToken">Canceled when the window closes.</param>
    public CaptureActions(
        Window window, MainViewModel model, CaptureStore captures, SettingsStore settings, ProxySession session,
        ProxyConnection connection, ILogger logger, CancellationToken cancellationToken)
    {
        _window = window;
        _model = model;
        _captures = captures;
        _settings = settings;
        _session = session;
        _connection = connection;
        _logger = logger;
        _cancellationToken = cancellationToken;
        PickHarFile = PickHarFileAsync;
        Commands = new CaptureCommands(
            new CopyCommands(
                new UiCommand(() => CopyAsync((capture, _) => Task.FromResult(CaptureCopy.Url(capture))).Forget(logger)),
                new UiCommand(() => CopyAsync(CaptureCopy.RawRequestAsync).Forget(logger)),
                new UiCommand(() => CopyAsync(CaptureCopy.RawResponseAsync).Forget(logger)),
                new UiCommand(() => CopyAsync(CaptureCopy.CurlAsync).Forget(logger)),
                new UiCommand(() => CopyRedactedSummaryAsync().Forget(logger))),
            new UiCommand(() => ShareSelectedAsync().Forget(logger)),
            new UiCommand(StopSharingSelected),
            new UiCommand(() => EditAndResendAsync().Forget(logger)),
            new UiCommand(() => ExportHarAsync().Forget(logger)));
    }

    public CaptureCommands Commands { get; }

    /// <summary>
    /// Asks where to save a HAR file, given a suggested name, and opens it for writing; null when the user cancels.
    /// Tests replace it, since they can't answer a system file dialog.
    /// </summary>
    public Func<string, Task<(Stream Stream, string Name)?>> PickHarFile { get; set; }

    private CaptureViewModel List => _model.Captures;

    /// <summary>Asks how much agents may see of the selected requests, with a preview, and shares them.</summary>
    public async Task ShareSelectedAsync()
    {
        var selected = SelectedRequests();
        if (selected.Count == 0)
        {
            return;
        }

        var inspected = List.SelectedRequest;
        var target = inspected is not null && selected.Contains(inspected) ? inspected : selected[0];
        var redactor = _model.Sharing.CreateRedactor();
        var current = _settings.Current;
        var name = $"{target.Method} {target.Url}";
        var dialog = new ShareDialog(
            selected.Count,
            name.Length > 90 ? name[..89] + "…" : name,
            current.AgentAccess,
            current.AgentDetail,
            target.SharedDetail,
            async detail => (await AgentService.DescribeAsync(target.Capture, detail, redactor, _cancellationToken)).Text,
            _logger);
        var choice = await dialog.ShowDialog<ShareChoice?>(_window);
        if (choice is null)
        {
            return;
        }

        if (choice.AllowSharedAccess)
        {
            _settings.Update(settings => settings with { AgentAccess = AgentAccess.Shared });
            _model.Agents.Refresh();
        }

        _captures.Share(selected.Select(request => request.Capture.Id), choice.Detail);
        _model.Notice = selected.Count == 1
            ? "Shared 1 request with agents."
            : $"Shared {selected.Count} requests with agents.";
    }

    /// <summary>Opens the selected request for editing and sends the result through the proxy.</summary>
    public async Task EditAndResendAsync()
    {
        if (List.SelectedRequest?.Capture is not { Kind: CaptureKind.Http } capture)
        {
            return;
        }

        var draft = await ResendDraft.LoadAsync(capture, _cancellationToken);
        var edit = await new ResendDialog(draft).ShowDialog<ResendEdit?>(_window);
        if (edit is null)
        {
            return;
        }

        var folder = _session.CaptureFolder;
        if (folder is null)
        {
            _model.Notice = NotSent;
            return;
        }

        var id = ++_resends;
        string? bodyFile;
        try
        {
            bodyFile = await edit.WriteBodyAsync(folder, _cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            DesktopLog.ResendBodyFailed(_logger, exception.GetType().FullName);
            _model.Notice = "Overture could not save the body to send, so the request wasn't sent.";
            return;
        }

        List.SelectWhenResent(id);
        _model.Notice = await _connection.SendAsync(edit.ToCommand(id, bodyFile), _cancellationToken)
            ? "Sent the request through the proxy."
            : NotSent;
    }

    /// <summary>Redacts the selected request, shows the summary for review, and copies it unless the user cancels.</summary>
    public async Task CopyRedactedSummaryAsync()
    {
        var capture = List.SelectedRequest?.Capture;
        var clipboard = _window.Clipboard;
        if (capture is null || clipboard is null)
        {
            return;
        }

        var (summary, redacted) = await CaptureCopy.SummaryAsync(capture, _model.Sharing.CreateRedactor(), _cancellationToken);
        var text = await new RedactedSummaryDialog(summary, redacted.Report).ShowDialog<string?>(_window);
        if (text is null)
        {
            return;
        }

        await clipboard.SetTextAsync(text);
        _model.Notice = "Copied the redacted summary.";
    }

    /// <summary>Redacts the selected requests, shows what was redacted, and saves them as a HAR file.</summary>
    public async Task ExportHarAsync()
    {
        var selected = SelectedRequests();
        if (selected.Count == 0)
        {
            return;
        }

        var har = await HarFile.PrepareAsync(
            selected.Select(request => request.Capture).ToArray(), _model.Sharing.CreateRedactor(), _cancellationToken);
        if (har.Entries.Count == 0)
        {
            _model.Notice = "A tunnel has no HTTP messages to export as HAR.";
            return;
        }

        if (!await new HarExportDialog(har).ShowDialog<bool>(_window) ||
            await PickHarFile(string.Create(CultureInfo.InvariantCulture, $"overture-{DateTime.Now:yyyy-MM-dd-HHmmss}.har"))
                is not var (stream, name))
        {
            return;
        }

        try
        {
            await using (stream)
            {
                await har.WriteAsync(stream, _cancellationToken);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            DesktopLog.HarExportFailed(_logger, exception.GetType().FullName);
            _model.Notice = $"Overture could not save {name}.";
            return;
        }

        var count = har.Entries.Count == 1 ? "1 request" : $"{har.Entries.Count} requests";
        _model.Notice = $"Saved {count} to {name}.";
    }

    /// <summary>The selected requests, or the one in the inspector when the list reports no selection.</summary>
    private IReadOnlyList<RequestViewModel> SelectedRequests()
    {
        return List.SelectedRequests.Count > 0
            ? List.SelectedRequests
            : List.SelectedRequest is not null ? [List.SelectedRequest] : [];
    }

    private void StopSharingSelected()
    {
        var shared = SelectedRequests().Where(request => request.IsShared).ToArray();
        if (shared.Length == 0)
        {
            return;
        }

        _captures.Share(shared.Select(request => request.Capture.Id), detail: null);
        _model.Notice = shared.Length == 1
            ? "Stopped sharing 1 request with agents."
            : $"Stopped sharing {shared.Length} requests with agents.";
    }

    /// <summary>Copies text made from the selected request and says what was copied.</summary>
    private async Task CopyAsync(Func<CapturedExchange, CancellationToken, Task<CopyText>> build)
    {
        var capture = List.SelectedRequest?.Capture;
        var clipboard = _window.Clipboard;
        if (capture is null || clipboard is null)
        {
            return;
        }

        var copy = await build(capture, _cancellationToken);
        if (copy.Text is not null)
        {
            await clipboard.SetTextAsync(copy.Text);
        }

        _model.Notice = copy.Notice;
    }

    private async Task<(Stream Stream, string Name)?> PickHarFileAsync(string suggestedName)
    {
        var file = await _window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export as HAR",
            SuggestedFileName = suggestedName,
            DefaultExtension = "har",
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType("HAR file") { Patterns = ["*.har"] }]
        });
        if (file is null)
        {
            return null;
        }

        using (file)
        {
            var stream = await file.OpenWriteAsync();
            if (stream.CanSeek)
            {
                // Replacing a longer file must not leave its end behind.
                stream.SetLength(0);
            }

            return (stream, file.Name);
        }
    }
}
