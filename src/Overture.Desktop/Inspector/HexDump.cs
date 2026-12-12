using System.Globalization;
using System.Text;

namespace Overture.Desktop.Inspector;

internal static class HexDump
{
    public const int CompactRowWidth = 8;
    public const int WideRowWidth = 16;

    public static string Format(ReadOnlySpan<byte> bytes, int bytesPerRow, int startOffset = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytesPerRow);
        const string digits = "0123456789ABCDEF";
        var dump = new StringBuilder();
        for (var index = 0; index < bytes.Length; index += bytesPerRow)
        {
            if (index > 0)
            {
                dump.AppendLine();
            }

            var row = bytes.Slice(index, Math.Min(bytesPerRow, bytes.Length - index));
            dump.Append((startOffset + index).ToString("X8", CultureInfo.InvariantCulture)).Append("  ");
            foreach (var value in row)
            {
                dump.Append(digits[value >> 4]).Append(digits[value & 15]).Append(' ');
            }

            dump.Append(' ', (bytesPerRow - row.Length) * 3).Append(" |");
            foreach (var value in row)
            {
                dump.Append(value is >= 0x20 and <= 0x7E ? (char)value : '.');
            }

            dump.Append('|');
        }

        return dump.ToString();
    }
}
