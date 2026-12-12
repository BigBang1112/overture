using Avalonia;
using AvaloniaHex;
using AvaloniaHex.Document;
using AvaloniaHex.Rendering;

namespace Overture.Desktop.Inspector;

/// <summary>Shows captured bytes with a byte-level selection, without allowing edits to the capture.</summary>
internal sealed class CaptureHexEditor : HexEditor
{
    public static readonly StyledProperty<ReadOnlyMemory<byte>> BytesProperty =
        AvaloniaProperty.Register<CaptureHexEditor, ReadOnlyMemory<byte>>(nameof(Bytes));

    public static readonly StyledProperty<int> StartOffsetProperty =
        AvaloniaProperty.Register<CaptureHexEditor, int>(nameof(StartOffset));

    private readonly CaptureOffsetColumn _offset = new() { IsHeaderVisible = true };

    static CaptureHexEditor()
    {
        BytesProperty.Changed.AddClassHandler<CaptureHexEditor>((editor, _) => editor.ReplaceDocument());
        StartOffsetProperty.Changed.AddClassHandler<CaptureHexEditor>((editor, _) => editor.UpdateOffset());
    }

    public CaptureHexEditor()
    {
        Columns.Add(_offset);
        Columns.Add(new HexColumn());
        Columns.Add(new AsciiColumn { IsHeaderVisible = true });
    }

    protected override Type StyleKeyOverride => typeof(HexEditor);

    public ReadOnlyMemory<byte> Bytes
    {
        get => GetValue(BytesProperty);
        set => SetValue(BytesProperty, value);
    }

    public int StartOffset
    {
        get => GetValue(StartOffsetProperty);
        set => SetValue(StartOffsetProperty, value);
    }

    private void ReplaceDocument()
    {
        var previous = Document;
        Document = Bytes.IsEmpty ? null : new MemoryBinaryDocument(Bytes.ToArray(), isReadOnly: true);
        previous?.Dispose();
    }

    private void UpdateOffset()
    {
        _offset.StartOffset = (ulong)StartOffset;
        HexView.InvalidateVisualLines();
    }
}
