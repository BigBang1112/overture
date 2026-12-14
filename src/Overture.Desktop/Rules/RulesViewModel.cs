using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Overture.Contracts.Agents;
using Overture.Contracts.Ipc.Commands;
using Overture.Contracts.Ipc.Events;
using Overture.Contracts.Rules;
using Overture.Desktop.Settings;

namespace Overture.Desktop.Rules;

/// <summary>
/// The rules workspace: the script being edited, the saved script the proxy runs when rules are on, and the problems
/// in both. Saving writes the file and, when rules are on, loads it into the proxy; the proxy keeps the last version
/// that compiled.
/// </summary>
internal sealed class RulesViewModel : INotifyPropertyChanged
{
    private static readonly TimeSpan AnalysisDelay = TimeSpan.FromMilliseconds(350);
    private static readonly int[] BodyLimitPresets = [1, 2, 4, 8, 16, 32, 64];
    private readonly SettingsStore _settings;
    private readonly RulesStore _store;
    private readonly ILogger _logger;
    private readonly ObservableCollection<ScriptProblem> _problems = [];
    private Func<ProxyCommand, CancellationToken, Task>? _send;
    private CancellationToken _cancellation;
    private CancellationTokenSource? _analysis;
    private IReadOnlyList<ScriptProblem> _compilerProblems = [];
    private IReadOnlyList<ScriptProblem> _loadProblems = [];
    private RulesChanged? _proxyState;
    private bool _analyzing;

    public RulesViewModel(SettingsStore settings, RulesStore store, ILogger logger)
    {
        _settings = settings;
        _store = store;
        _logger = logger;
        SavedText = store.Load();
        EditedText = SavedText;
        IsEnabled = settings.Current.RulesEnabled;
        Problems = new ReadOnlyObservableCollection<ScriptProblem>(_problems);
        SaveCommand = new UiCommand(() => SaveAsync().Forget(_logger));
        UpdateStatus();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Compiler messages for the edited script, then load errors the proxy reported for the saved one.</summary>
    public ReadOnlyObservableCollection<ScriptProblem> Problems { get; }

    public UiCommand SaveCommand { get; }

    public string FilePath => _store.FilePath;

    public string SavedText { get; private set; }

    /// <summary>The editor's text, which the view keeps up to date as the user types.</summary>
    public string EditedText
    {
        get;
        set
        {
            if (SetField(ref field, value ?? string.Empty))
            {
                Changed(nameof(IsDirty));
                Changed(nameof(Title));
                ScheduleAnalysis();
            }
        }
    } = string.Empty;

    public bool IsDirty => !string.Equals(EditedText, SavedText, StringComparison.Ordinal);

    public string Title => IsDirty ? "rules.csx (not saved)" : "rules.csx";

    /// <summary>Whether the proxy runs the saved script. Turning it on loads the saved script, not unsaved edits.</summary>
    public bool IsEnabled
    {
        get;
        set
        {
            if (SetField(ref field, value))
            {
                _settings.Update(settings => settings with { RulesEnabled = value });
                _proxyState = null;
                UpdateStatus();
                SendScriptAsync().Forget(_logger);
            }
        }
    }

    /// <summary>The body limits the user can pick, as the inspector shows sizes.</summary>
    public IReadOnlyList<string> BodyLimitChoices { get; } =
        [.. BodyLimitPresets.Select(mebibytes => RuleLimits.Describe(mebibytes * RuleLimits.BytesPerMiB))];

    /// <summary>
    /// Where the largest body rules can read or replace is in <see cref="BodyLimitChoices"/>, or -1 for a limit set by
    /// hand in the settings file. Changing it takes effect without reloading the script.
    /// </summary>
    public int BodyLimitIndex
    {
        get => Array.IndexOf(BodyLimitPresets, _settings.Current.RulesBodyLimitMiB);
        set
        {
            if (value < 0 || value >= BodyLimitPresets.Length || value == BodyLimitIndex)
            {
                return;
            }

            var limit = BodyLimitPresets[value];
            _settings.Update(settings => settings with { RulesBodyLimitMiB = limit });
            Changed(nameof(BodyLimitIndex));
            SendAsync(new SetRuleBodyLimit(limit)).Forget(_logger);
        }
    }

    public string StatusText
    {
        get;
        private set => SetField(ref field, value);
    } = string.Empty;

    /// <summary>Whether the status reports a script that is not running as saved.</summary>
    public bool HasStatusError
    {
        get;
        private set => SetField(ref field, value);
    }

    public bool HasProblems
    {
        get;
        private set => SetField(ref field, value);
    }

    public string ProblemsTitle
    {
        get;
        private set => SetField(ref field, value);
    } = "Problems";

    /// <summary>Raised after <see cref="Problems"/> changes, so the editor can redraw its underlines.</summary>
    public event EventHandler? ProblemsChanged;

    /// <summary>Raised after the app, not the editor, replaces <see cref="EditedText"/>, so the editor shows it.</summary>
    public event EventHandler? TextReplaced;

    /// <summary>The script an agent proposed, until the user applies or discards it.</summary>
    public RulesProposal? Proposal
    {
        get;
        private set
        {
            if (SetField(ref field, value))
            {
                Changed(nameof(HasProposal));
                Changed(nameof(ProposalText));
            }
        }
    }

    public bool HasProposal => Proposal is not null;

    public string ProposalText => Proposal is { } proposal ? $"An agent proposed a change: {proposal.Summary}" : string.Empty;

    /// <summary>What the user did with the latest proposal, or null when there was none.</summary>
    public RulesProposalState? LastProposalState { get; private set; }

    /// <summary>Compiler and load messages the proxy reported for the script it was last given.</summary>
    public IReadOnlyList<ScriptDiagnostic> ProxyDiagnostics => _proxyState?.Diagnostics ?? [];

    /// <summary>Shows an agent's script for the user to review, in place of any earlier proposal.</summary>
    public void Propose(RulesProposal proposal)
    {
        Proposal = proposal;
        LastProposalState = RulesProposalState.Pending;
    }

    /// <summary>Puts the proposed script in the editor and saves it, which loads it when rules are on.</summary>
    /// <returns>Whether the script was saved.</returns>
    public async Task<bool> ApplyProposalAsync()
    {
        if (Proposal is not { } proposal)
        {
            return false;
        }

        EditedText = proposal.Script;
        TextReplaced?.Invoke(this, EventArgs.Empty);
        await SaveAsync();
        if (IsDirty)
        {
            // Saving failed, and the status says so; the proposal stays for another try.
            return false;
        }

        Proposal = null;
        LastProposalState = RulesProposalState.Applied;
        return true;
    }

    public void DiscardProposal()
    {
        if (Proposal is not null)
        {
            Proposal = null;
            LastProposalState = RulesProposalState.Discarded;
        }
    }

    /// <summary>Sends the body limit and, when rules are on, the saved script to a newly started proxy.</summary>
    public void Connect(Func<ProxyCommand, CancellationToken, Task> send, CancellationToken cancellationToken)
    {
        _send = send;
        _cancellation = cancellationToken;
        _proxyState = null;
        UpdateStatus();
        ConnectAsync().Forget(_logger);
    }

    public void Disconnect()
    {
        _send = null;
        _proxyState = null;
        UpdateStatus();
    }

    public void Apply(RulesChanged changed)
    {
        _proxyState = changed;
        _loadProblems = changed.Diagnostics
            .Where(diagnostic => diagnostic.Id.StartsWith("OVR", StringComparison.Ordinal))
            .Select(diagnostic => new ScriptProblem(
                diagnostic.Severity, diagnostic.Id, diagnostic.Message, -1, 0, diagnostic.Line, diagnostic.Column))
            .ToArray();
        RefreshProblems();
        UpdateStatus();
    }

    /// <summary>Saves the edited script and, when rules are on, loads it into the proxy.</summary>
    public async Task SaveAsync()
    {
        var text = EditedText;
        if (!_store.Save(text))
        {
            StatusText = $"Could not save the script to {FilePath}.";
            HasStatusError = true;
            return;
        }

        SavedText = text;
        Changed(nameof(SavedText));
        Changed(nameof(IsDirty));
        Changed(nameof(Title));
        _loadProblems = [];
        RefreshProblems();
        if (IsEnabled)
        {
            _proxyState = null;
            UpdateStatus();
            await SendScriptAsync();
        }
    }

    /// <summary>
    /// Starts checking the edited script as it changes. The view calls this when it is first shown: the compiler
    /// takes tens of megabytes, so it loads only once someone looks at the script.
    /// </summary>
    public void StartAnalysis()
    {
        if (_analyzing)
        {
            return;
        }

        _analyzing = true;
        ScheduleAnalysis();
    }

    /// <summary>Analyzes the edited script now instead of after the typing pause; for tests.</summary>
    internal async Task AnalyzeNowAsync()
    {
        _analysis?.Cancel();
        var text = EditedText;
        _compilerProblems = await Task.Run(() => ScriptAnalyzer.Diagnose(text, CancellationToken.None));
        RefreshProblems();
    }

    private async Task ConnectAsync()
    {
        // The limit goes first, so the script's first calls already use it.
        await SendAsync(new SetRuleBodyLimit(_settings.Current.RulesBodyLimitMiB));
        await SendScriptAsync();
    }

    private Task SendScriptAsync()
    {
        return SendAsync(new ConfigureRules(IsEnabled ? SavedText : null));
    }

    private async Task SendAsync(ProxyCommand command)
    {
        if (_send is not { } send)
        {
            return;
        }

        try
        {
            await send(command, _cancellation);
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // The proxy stopped; Connect sends the limit and script again to the next one.
        }
    }

    private void ScheduleAnalysis()
    {
        if (!_analyzing)
        {
            return;
        }

        _analysis?.Cancel();
        _analysis?.Dispose();
        _analysis = new CancellationTokenSource();
        AnalyzeAfterPauseAsync(EditedText, _analysis.Token).Forget(_logger);
    }

    private async Task AnalyzeAfterPauseAsync(string text, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(AnalysisDelay, cancellationToken);
            var problems = await Task.Run(() => ScriptAnalyzer.Diagnose(text, cancellationToken), cancellationToken);
            if (!cancellationToken.IsCancellationRequested)
            {
                _compilerProblems = problems;
                RefreshProblems();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private void RefreshProblems()
    {
        _problems.Clear();
        foreach (var problem in _compilerProblems.Concat(_loadProblems))
        {
            _problems.Add(problem);
        }

        HasProblems = _problems.Count > 0;
        var errors = _problems.Count(problem => problem.IsError);
        var warnings = _problems.Count - errors;
        ProblemsTitle = (errors, warnings) switch
        {
            (0, 0) => "No problems",
            (_, 0) => errors == 1 ? "1 error" : $"{errors} errors",
            (0, _) => warnings == 1 ? "1 warning" : $"{warnings} warnings",
            _ => $"{errors} {(errors == 1 ? "error" : "errors")}, {warnings} {(warnings == 1 ? "warning" : "warnings")}"
        };
        ProblemsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateStatus()
    {
        HasStatusError = _proxyState?.Error is not null;
        StatusText = (IsEnabled, _send, _proxyState) switch
        {
            (false, _, _) => "Off · the proxy forwards traffic unchanged",
            (true, null, _) => "On · waiting for the proxy",
            (true, _, null) => "Loading the script…",
            (true, _, { Error: { } error }) => error,
            (true, _, { ActiveVersion: { } version }) => $"Running version {version}",
            _ => "Off"
        };
    }

    private void Changed(string property)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string property = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        Changed(property);
        return true;
    }
}
