using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Search;
using Microsoft.Extensions.Logging.Abstractions;

namespace Overture.Desktop.Inspector;

/// <summary>
/// Read-only text for captured payloads. Only the lines on screen are laid out, so bodies of many megabytes scroll
/// smoothly, and the search panel finds text in all of it.
/// </summary>
internal sealed class PayloadEditor : TextEditor
{
    public static readonly StyledProperty<string?> PayloadProperty =
        AvaloniaProperty.Register<PayloadEditor, string?>(nameof(Payload));

    private DisplayText _display = DisplayText.Create(string.Empty);

    static PayloadEditor()
    {
        PayloadProperty.Changed.AddClassHandler<PayloadEditor>((editor, _) => editor.ShowPayload());
    }

    public PayloadEditor()
    {
        Classes.Add("payload");
        IsReadOnly = true;
        WordWrap = true;
        Options.EnableHyperlinks = false;
        Options.EnableEmailHyperlinks = false;
        Options.HighlightCurrentLine = false;
        SearchPanel.Install(this);
        AddHandler(KeyDownEvent, OnKeyDownTunnel, RoutingStrategies.Tunnel);
    }

    public string? Payload
    {
        get => GetValue(PayloadProperty);
        set => SetValue(PayloadProperty, value);
    }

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

    private void ShowPayload()
    {
        _display = DisplayText.Create(Payload ?? string.Empty);
        Document = new TextDocument(_display.Text);
        ScrollToHome();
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
