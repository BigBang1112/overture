using Overture.Desktop.Inspector;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class HexDumpTests
{
    [Test]
    public async Task Format_FullAndPartialRows_AlignsOffsetsBytesAndAscii()
    {
        // Arrange
        byte[] bytes = [0x00, 0x20, 0x41, 0x7E, 0x7F, 0xFF, 0x2E, 0x5A, 0x30, 0x09];

        // Act
        var rows = HexDump.Format(bytes, HexDump.CompactRowWidth, startOffset: 32).Split(Environment.NewLine);

        // Assert
        await Assert.That(rows.Length).IsEqualTo(2);
        await Assert.That(rows[0]).IsEqualTo("00000020  00 20 41 7E 7F FF 2E 5A  |. A~...Z|");
        await Assert.That(rows[1]).StartsWith("00000028  30 09");
        await Assert.That(rows[1]).EndsWith("|0.|");
        await Assert.That(rows[1].IndexOf('|')).IsEqualTo(rows[0].IndexOf('|'));
    }
}
