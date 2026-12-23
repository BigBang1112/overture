using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace Overture.Desktop.Rules;

/// <summary>
/// Shows the parameters of the call being written, above the caret's line so the completion list fits below, with the current
/// one emphasized. It follows the caret, and closes once the caret leaves the call.
/// </summary>
internal sealed class SignatureHelp : Popup
{
    private readonly TextBlock _signature = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _overload = new() { Classes = { "muted" } };
    private TextEditor? _editor;
    private ILogger? _logger;
    private CancellationTokenSource? _updating;
    private ScriptSignatures? _signatures;
    private int _selected;
    private bool _userSelected;

    public SignatureHelp()
    {
        Placement = PlacementMode.TopEdgeAlignedLeft;
        AutomationProperties.SetLiveSetting(_signature, AutomationLiveSetting.Polite);
        var layout = new DockPanel();
        DockPanel.SetDock(_overload, Dock.Left);
        _overload.Margin = new Thickness(0, 0, 10, 0);
        layout.Children.Add(_overload);
        layout.Children.Add(_signature);
        Child = new Border { Classes = { "editor-popup", "signature-help" }, Child = layout };
    }

    /// <summary>The text shown; for tests.</summary>
    internal string Text => string.Concat(_signature.Inlines!.OfType<Run>().Select(run => run.Text));

    /// <summary>The emphasized parameter; for tests.</summary>
    internal string? CurrentParameter =>
        _signature.Inlines!.OfType<Run>().FirstOrDefault(run => run.FontWeight == FontWeight.Bold)?.Text;

    public void Attach(TextEditor editor, ILogger logger)
    {
        _editor = editor;
        _logger = logger;
        PlacementTarget = editor.TextArea.TextView;
        editor.TextArea.Caret.PositionChanged += (_, _) =>
        {
            if (IsOpen || _updating is not null)
            {
                Update();
            }
        };
        editor.TextArea.TextView.ScrollOffsetChanged += (_, _) => Place();
        editor.TextArea.LostFocus += (_, _) => Close();
    }

    /// <summary>Shows the call around the caret, or closes when there is none.</summary>
    public void Update()
    {
        UpdateAsync().Forget(_logger!);
    }

    public new void Close()
    {
        _updating?.Cancel();
        _updating = null;
        _signatures = null;
        IsOpen = false;
    }

    /// <summary>Handles Escape, and the arrows when there are overloads to choose from.</summary>
    /// <returns>Whether the key was used.</returns>
    public bool HandleKey(Key key)
    {
        var signatures = _signatures;
        if (!IsOpen || signatures is null)
        {
            return false;
        }

        if (key == Key.Escape)
        {
            Close();
            return true;
        }

        if (key is not (Key.Up or Key.Down) || signatures.Items.Count < 2)
        {
            return false;
        }

        var count = signatures.Items.Count;
        _selected = (_selected + (key == Key.Down ? 1 : count - 1)) % count;
        _userSelected = true;
        ShowSelected();
        return true;
    }

    private async Task UpdateAsync()
    {
        if (_updating is not null)
        {
            await _updating.CancelAsync();
        }

        using var updating = new CancellationTokenSource();
        _updating = updating;
        var text = _editor!.Text;
        var caret = _editor.CaretOffset;
        try
        {
            var found = await ScriptAnalyzer.RunAsync(token => ScriptAnalyzer.Signatures(text, caret, token), updating.Token);
            if (!updating.IsCancellationRequested)
            {
                Show(found);
            }
        }
        finally
        {
            if (ReferenceEquals(_updating, updating))
            {
                _updating = null;
            }
        }
    }

    private void Show(ScriptSignatures? found)
    {
        if (found is null)
        {
            _signatures = null;
            IsOpen = false;
            return;
        }

        // An overload the user chose stays while they write the same call.
        var sameCall = _signatures is not null && _signatures.Start == found.Start && _signatures.Items.Count == found.Items.Count;
        if (!sameCall || !_userSelected)
        {
            _selected = found.Selected;
            _userSelected = false;
        }

        _signatures = found;
        ShowSelected();
        Place();
        IsOpen = true;
    }

    private void ShowSelected()
    {
        var signatures = _signatures!;
        var signature = signatures.Items[_selected];
        _overload.IsVisible = signatures.Items.Count > 1;
        _overload.Text = string.Create(CultureInfo.CurrentCulture, $"↑↓ {_selected + 1} of {signatures.Items.Count}");

        var inlines = _signature.Inlines!;
        inlines.Clear();
        inlines.Add(new Run(signature.Head + "("));
        for (var index = 0; index < signature.Parameters.Count; index++)
        {
            if (index > 0)
            {
                inlines.Add(new Run(", "));
            }

            var parameter = new Run(signature.Parameters[index]);
            if (index == signature.ActiveParameter)
            {
                parameter.FontWeight = FontWeight.Bold;
                parameter.Bind(TextElement.ForegroundProperty, this.GetResourceObservable("CaptureAccent"));
            }

            inlines.Add(parameter);
        }

        inlines.Add(new Run(")"));
    }

    private void Place()
    {
        var signatures = _signatures;
        if (signatures is null || _editor?.Document is null || signatures.Start > _editor.Document.TextLength)
        {
            return;
        }

        var document = _editor.Document;

        var view = _editor.TextArea.TextView;
        view.EnsureVisualLines();

        // Over the line being written: at the call's parenthesis, or at the line's first argument when the call began
        // on an earlier line.
        var line = document.GetLineByOffset(_editor.CaretOffset);
        var anchor = signatures.Start >= line.Offset
            ? signatures.Start
            : Math.Min(_editor.CaretOffset, TextUtilities.GetWhitespaceAfter(document, line.Offset).EndOffset);
        var position = new TextViewPosition(document.GetLocation(anchor));
        var top = view.GetVisualPosition(position, VisualYPosition.LineTop) - view.ScrollOffset;
        var bottom = view.GetVisualPosition(position, VisualYPosition.LineBottom) - view.ScrollOffset;
        // Not empty: Avalonia places a popup with an empty rectangle at the corner of its target.
        PlacementRect = new Rect(top.X, top.Y - 2, 1, bottom.Y - top.Y + 4);
    }
}
