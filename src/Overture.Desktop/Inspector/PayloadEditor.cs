using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Styling;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using AvaloniaEdit.Search;
using AvaloniaEdit.TextMate;
using Microsoft.Extensions.Logging.Abstractions;
using TextMateSharp.Grammars;
using TextMateSharp.Themes;

namespace Overture.Desktop.Inspector;

/// <summary>
/// Read-only text for captured payloads. Only the lines on screen are laid out, so bodies of many megabytes scroll
/// smoothly, and the search panel finds text in all of it.
/// </summary>
internal sealed class PayloadEditor : TextEditor
{
    public static readonly StyledProperty<string?> PayloadProperty =
        AvaloniaProperty.Register<PayloadEditor, string?>(nameof(Payload));

    public static readonly StyledProperty<string?> SyntaxProperty =
        AvaloniaProperty.Register<PayloadEditor, string?>(nameof(Syntax));

    /// <summary>
    /// Payloads longer than this stay plain: highlighting tokenizes the whole text, which takes a while and a lot of
    /// memory for many megabytes.
    /// </summary>
    private const int HighlightLimit = 2 * 1024 * 1024;

    private static RegistryOptions? s_grammars;
    private static IRawTheme? s_darkTheme;
    private static IRawTheme? s_lightTheme;

    private readonly SearchMatchRenderer _matches;
    private DisplayText _display = DisplayText.Create(string.Empty);
    private TextMate.Installation? _highlighting;
    private int _matchColumn;
    private bool _scrollPending;

    static PayloadEditor()
    {
        PayloadProperty.Changed.AddClassHandler<PayloadEditor>((editor, _) => editor.ShowPayload());
        SyntaxProperty.Changed.AddClassHandler<PayloadEditor>((editor, _) => editor.Highlight());
    }

    public PayloadEditor()
    {
        Classes.Add("payload");
        IsReadOnly = true;
        WordWrap = false;
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
        Options.EnableHyperlinks = false;
        Options.EnableEmailHyperlinks = false;
        Options.HighlightCurrentLine = false;
        SearchPanel.Install(this);
        _matches = new SearchMatchRenderer(() => SearchHighlight.MatchBrush(this));
        TextArea.TextView.BackgroundRenderers.Add(_matches);
        AddHandler(KeyDownEvent, OnKeyDownTunnel, RoutingStrategies.Tunnel);
        SizeChanged += (_, _) => TokenizeVisibleLines();
    }

    public string? Payload
    {
        get => GetValue(PayloadProperty);
        set => SetValue(PayloadProperty, value);
    }

    /// <summary>The file extension whose grammar highlights the payload, such as ".json"; none for plain text.</summary>
    public string? Syntax
    {
        get => GetValue(SyntaxProperty);
        set => SetValue(SyntaxProperty, value);
    }

    /// <summary>The grammar highlighting the payload, if any; for tests.</summary>
    internal string? HighlightedScope { get; private set; }

    private static RegistryOptions Grammars => s_grammars ??= new RegistryOptions(ThemeName.DarkPlus);

    protected override Type StyleKeyOverride => typeof(TextEditor);

    /// <summary>The selected text as captured, without the line breaks added to show long lines.</summary>
    public string SelectedOriginalText
    {
        get
        {
            var selection = TextArea.Selection;
            return selection.IsEmpty || selection is RectangleSelection
                ? selection.GetText()
                : _display.Original(selection.SurroundingSegment.Offset, selection.SurroundingSegment.Length);
        }
    }

    /// <summary>The line the first match of the search term is on, or 0 when there is none; for tests.</summary>
    internal int FirstMatchLine { get; private set; }
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SearchHighlight.TermProperty)
        {
            MarkMatches();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged += OnThemeChanged;
        ApplyTheme();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnThemeChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void ShowPayload()
    {
        _display = DisplayText.Create(Payload ?? string.Empty);
        Document = new TextDocument(_display.Text);
        ScrollToHome();
        Highlight();
        TokenizeOnceLaidOut();
        MarkMatches();
    }

    /// <summary>Marks the search term and scrolls to its first occurrence, which may be far down a long body.</summary>
    private void MarkMatches()
    {
        var term = SearchHighlight.GetTerm(this);
        _matches.Term = term;
        TextArea.TextView.InvalidateLayer(KnownLayer.Background);
        var index = string.IsNullOrEmpty(term) ? -1 : _display.Text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            FirstMatchLine = 0;
            return;
        }

        var line = Document.GetLineByOffset(index);
        FirstMatchLine = line.LineNumber;
        _matchColumn = index - line.Offset + 1;
        var textView = TextArea.TextView;
        if (textView.VisualLinesValid)
        {
            ScrollTo(FirstMatchLine, _matchColumn);
        }
        else if (!_scrollPending)
        {
            // A new document has no layout yet to scroll within.
            _scrollPending = true;
            textView.VisualLinesChanged += ScrollToMatchOnceLaidOut;
        }
    }

    private void ScrollToMatchOnceLaidOut(object? sender, EventArgs e)
    {
        TextArea.TextView.VisualLinesChanged -= ScrollToMatchOnceLaidOut;
        _scrollPending = false;
        if (FirstMatchLine > 0)
        {
            ScrollTo(FirstMatchLine, _matchColumn);
        }
    }

    /// <summary>
    /// Highlighting colors a line only once the background tokenizer has reached it, and it repaints for finished
    /// tokens only within the lines it last saw on screen. A new document is laid out after that, often at a new
    /// size, so the visible lines are tokenized again once they exist; otherwise they can stay plain until scrolled.
    /// </summary>
    private void TokenizeOnceLaidOut()
    {
        var textView = TextArea.TextView;
        void OnVisualLinesChanged(object? sender, EventArgs e)
        {
            textView.VisualLinesChanged -= OnVisualLinesChanged;
            TokenizeVisibleLines();
        }

        textView.VisualLinesChanged += OnVisualLinesChanged;
    }

    private void TokenizeVisibleLines()
    {
        _highlighting?.EditorModel?.InvalidateViewPortLines();
    }

    private void Highlight()
    {
        var scope = Syntax is { } extension && _display.Text.Length <= HighlightLimit &&
            Grammars.GetLanguageByExtension(extension) is { } language
                ? Grammars.GetScopeByLanguageId(language.Id)
                : null;
        if (scope == HighlightedScope)
        {
            return;
        }

        HighlightedScope = scope;
        if (scope is null)
        {
            _highlighting?.Dispose();
            _highlighting = null;
            return;
        }

        if (_highlighting is null)
        {
            _highlighting = this.InstallTextMate(Grammars);
            ApplyTheme();
        }

        _highlighting.SetGrammar(scope);
        TokenizeOnceLaidOut();
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        ApplyTheme();
    }

    private void ApplyTheme()
    {
        _highlighting?.SetTheme(ActualThemeVariant == ThemeVariant.Light
            ? s_lightTheme ??= Grammars.LoadTheme(ThemeName.LightPlus)
            : s_darkTheme ??= Grammars.LoadTheme(ThemeName.DarkPlus));
    }

    /// <summary>
    /// Copies the selection itself when long lines were broken up, so the clipboard gets the text as captured.
    /// </summary>
    private void OnKeyDownTunnel(object? sender, KeyEventArgs e)
    {
        if (!_display.HasBreaks || TextArea.Selection.IsEmpty ||
            TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard ||
            Application.Current?.PlatformSettings?.HotkeyConfiguration.Copy.Any(gesture => gesture.Matches(e)) != true)
        {
            return;
        }

        e.Handled = true;
        clipboard.SetTextAsync(SelectedOriginalText).Forget(Logger);
    }

    private static ILogger Logger =>
        (Application.Current as App)?.LoggerFactory.CreateLogger("Overture.Desktop") ?? NullLogger.Instance;
}
