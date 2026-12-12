using Avalonia;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Search;

namespace Overture.Desktop.Inspector;

/// <summary>
/// Read-only text for captured payloads. Only the lines on screen are laid out, so bodies of many megabytes scroll
/// smoothly, and the search panel finds text in all of it.
/// </summary>
internal sealed class PayloadEditor : TextEditor
{
    public static readonly StyledProperty<string?> PayloadProperty =
        AvaloniaProperty.Register<PayloadEditor, string?>(nameof(Payload));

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
    }

    public string? Payload
    {
        get => GetValue(PayloadProperty);
        set => SetValue(PayloadProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(TextEditor);

    private void ShowPayload()
    {
        Document = new TextDocument(Payload ?? string.Empty);
        ScrollToHome();
    }
}
