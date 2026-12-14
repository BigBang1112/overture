using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Rendering;
using AvaloniaEdit.TextMate;
using TextMateSharp.Grammars;

namespace Overture.Desktop.Rules;

public sealed partial class RulesWorkspaceView : UserControl
{
    private readonly ProblemRenderer _problems;
    private readonly ILogger _logger;
    private RegistryOptions? _registry;
    private TextMate.Installation? _highlighting;
    private RulesViewModel? _rules;
    private CompletionWindow? _completion;
    private CancellationTokenSource? _completing;
    private bool _loadingText;
    private int _textVersion;

    public RulesWorkspaceView()
    {
        InitializeComponent();
        _logger = (Application.Current as App)?.LoggerFactory.CreateLogger("Overture.Desktop")
            ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        _problems = new ProblemRenderer(SeverityBrushFor);
        var options = ScriptEditor.Options;
        options.ConvertTabsToSpaces = true;
        options.IndentationSize = 4;
        options.HighlightCurrentLine = true;
        options.EnableHyperlinks = false;
        options.EnableEmailHyperlinks = false;
        ScriptEditor.TextArea.TextView.BackgroundRenderers.Add(_problems);

        // Space, without the editor's dotted rule, between the line numbers and the code.
        foreach (var rule in ScriptEditor.TextArea.LeftMargins.OfType<Avalonia.Controls.Shapes.Line>())
        {
            rule.IsVisible = false;
        }

        ScriptEditor.TextArea.LeftMargins.Add(new Border { Width = 16 });
        ScriptEditor.Bind(TextEditor.LineNumbersForegroundProperty, this.GetResourceObservable("CaptureMuted"));
        ScriptEditor.TextChanged += OnTextChanged;
        ScriptEditor.TextArea.TextEntering += OnTextEntering;
        ScriptEditor.TextArea.TextEntered += OnTextEntered;
        ScriptEditor.TextArea.AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
        ProblemList.SelectionChanged += (_, _) => GoToSelectedProblem();
        ReviewProposalButton.Click += (_, _) => ReviewProposalAsync().Forget(_logger);
        DiscardBannerProposalButton.Click += (_, _) => _rules?.DiscardProposal();

        // Save uses the platform's command key: Ctrl on Windows and Linux, Cmd on macOS.
        var commandKey = Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;
        SaveRulesButton.HotKey = new KeyGesture(Key.S, commandKey);
        ToolTip.SetTip(
            SaveRulesButton,
            $"Save the script and, when rules are on, apply it ({SaveRulesButton.HotKey.ToString("p", null)})");
    }

    /// <summary>The open completion list, if any; for tests.</summary>
    internal CompletionWindow? Completion => _completion;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_rules is not null)
        {
            _rules.ProblemsChanged -= OnProblemsChanged;
            _rules.TextReplaced -= OnTextReplaced;
        }

        _rules = DataContext as RulesViewModel;
        if (_rules is not null)
        {
            _loadingText = true;
            try
            {
                ScriptEditor.Text = _rules.EditedText;
            }
            finally
            {
                _loadingText = false;
            }

            _rules.ProblemsChanged += OnProblemsChanged;
            _rules.TextReplaced += OnTextReplaced;
            OnProblemsChanged(this, EventArgs.Empty);
            if (TopLevel.GetTopLevel(this) is not null)
            {
                _rules.StartAnalysis();
            }
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_highlighting is null)
        {
            _registry = new RegistryOptions(ThemeName.DarkPlus);
            _highlighting = ScriptEditor.InstallTextMate(_registry);
            _highlighting.SetGrammar(_registry.GetScopeByLanguageId(_registry.GetLanguageByExtension(".cs").Id));
        }

        ApplyEditorTheme();
        ActualThemeVariantChanged += OnThemeChanged;
        _rules?.StartAnalysis();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnThemeChanged;
        _completion?.Close();
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>The underline color in this view's current theme.</summary>
    private IBrush SeverityBrushFor(bool isError)
    {
        var key = isError ? "RulesError" : "RulesWarning";
        return this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush
            ? brush
            : isError ? Brushes.Red : Brushes.DarkOrange;
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        ApplyEditorTheme();
    }

    private void ApplyEditorTheme()
    {
        if (_highlighting is null || _registry is null)
        {
            return;
        }

        var dark = ActualThemeVariant == ThemeVariant.Dark;
        _highlighting.SetTheme(_registry.LoadTheme(dark ? ThemeName.DarkPlus : ThemeName.LightPlus));
        ScriptEditor.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
    }

    private void OnTextChanged(object? sender, EventArgs e)
    {
        _textVersion++;
        if (!_loadingText && _rules is not null)
        {
            _rules.EditedText = ScriptEditor.Text;
        }
    }

    /// <summary>Shows text the app put in the script, as one edit the user can undo.</summary>
    private void OnTextReplaced(object? sender, EventArgs e)
    {
        if (_rules is null || ScriptEditor.Text == _rules.EditedText)
        {
            return;
        }

        _loadingText = true;
        try
        {
            ScriptEditor.Document.Replace(0, ScriptEditor.Document.TextLength, _rules.EditedText);
        }
        finally
        {
            _loadingText = false;
        }
    }

    /// <summary>Shows an agent's proposed script as a diff and applies or discards it as the user chooses.</summary>
    internal async Task ReviewProposalAsync()
    {
        if (_rules?.Proposal is not { } proposal || TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }

        var dialog = new RulesProposalDialog(proposal, _rules.SavedText, _rules.IsDirty, _rules.IsEnabled);
        var choice = await dialog.ShowDialog<bool?>(owner);
        if (!ReferenceEquals(_rules.Proposal, proposal))
        {
            // A newer proposal arrived while the dialog was open; it gets its own review.
            return;
        }

        if (choice == true)
        {
            await _rules.ApplyProposalAsync();
        }
        else if (choice == false)
        {
            _rules.DiscardProposal();
        }
    }

    private void OnProblemsChanged(object? sender, EventArgs e)
    {
        _problems.Problems = _rules?.Problems.ToArray() ?? [];
        ScriptEditor.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
    }

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            ShowCompletionAsync().Forget(_logger);
        }
    }

    private void OnTextEntering(object? sender, TextInputEventArgs e)
    {
        // Typing something other than part of a name, such as ( or a space, accepts the highlighted completion.
        if (_completion is not null && e.Text is { Length: > 0 } text && !IsNamePart(text[0]))
        {
            _completion.CompletionList.RequestInsertion(e);
        }
    }

    private void OnTextEntered(object? sender, TextInputEventArgs e)
    {
        if (e.Text is not { Length: 1 } text || _completion is not null)
        {
            return;
        }

        var caret = ScriptEditor.CaretOffset;
        var startsName = IsNamePart(text[0]) && !char.IsDigit(text[0]) &&
            (caret < 2 || !IsNamePart(ScriptEditor.Document.GetCharAt(caret - 2)));
        if (text[0] == '.' || startsName)
        {
            ShowCompletionAsync().Forget(_logger);
        }
    }

    private async Task ShowCompletionAsync()
    {
        if (_completing is not null)
        {
            await _completing.CancelAsync();
        }

        using var completing = new CancellationTokenSource();
        _completing = completing;
        var text = ScriptEditor.Text;
        var caret = ScriptEditor.CaretOffset;
        var version = _textVersion;
        ScriptCompletions result;
        try
        {
            result = await Task.Run(() => ScriptAnalyzer.Complete(text, caret, completing.Token), completing.Token);
        }
        catch (OperationCanceledException) when (completing.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            if (ReferenceEquals(_completing, completing))
            {
                _completing = null;
            }
        }

        // The user kept typing or moved on; the window filters as they type, so only a stale start matters.
        if (result.Items.Count == 0 || _completion is not null || ScriptEditor.CaretOffset < result.Start ||
            (version != _textVersion && ScriptEditor.CaretOffset < caret))
        {
            return;
        }

        var window = new CompletionWindow(ScriptEditor.TextArea)
        {
            StartOffset = result.Start,
            EndOffset = ScriptEditor.CaretOffset,
            CloseWhenCaretAtBeginning = true
        };
        foreach (var item in result.Items)
        {
            window.CompletionList.CompletionData.Add(new ScriptCompletionData(item));
        }

        var typed = ScriptEditor.Document.GetText(result.Start, ScriptEditor.CaretOffset - result.Start);
        if (typed.Length > 0)
        {
            window.CompletionList.SelectItem(typed);
        }

        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_completion, window))
            {
                _completion = null;
            }
        };
        _completion = window;
        window.Show();
    }

    private void GoToSelectedProblem()
    {
        if (ProblemList.SelectedItem is not ScriptProblem problem || ScriptEditor.Document is not { } document)
        {
            return;
        }

        int start;
        var length = 0;
        if (problem.Start >= 0)
        {
            start = Math.Min(problem.Start, document.TextLength);
            length = Math.Min(problem.Length, document.TextLength - start);
        }
        else if (problem.Line is > 0 && problem.Line <= document.LineCount)
        {
            var line = document.GetLineByNumber(problem.Line);
            start = line.Offset + Math.Min(Math.Max(problem.Column - 1, 0), line.Length);
        }
        else
        {
            return;
        }

        ScriptEditor.Select(start, length);
        ScriptEditor.CaretOffset = start + length;
        var location = document.GetLocation(start);
        ScriptEditor.ScrollTo(location.Line, location.Column);
        ScriptEditor.TextArea.Focus();
    }

    private static bool IsNamePart(char character)
    {
        return char.IsLetterOrDigit(character) || character == '_';
    }
}
