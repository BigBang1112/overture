using AvaloniaHex.Rendering;

namespace Overture.Desktop.Inspector;

internal sealed class CaptureOffsetColumn : OffsetColumn
{
    public ulong StartOffset { get; set; }

    protected override string FormatOffset(ulong offset)
    {
        return base.FormatOffset(StartOffset + offset);
    }
}
