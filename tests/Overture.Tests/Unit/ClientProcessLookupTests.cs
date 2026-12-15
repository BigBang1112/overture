using System.Net;
using Overture.Proxy.Transport;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class ClientProcessLookupTests
{
    private const string Header =
        "  sl  local_address rem_address   st tx_queue rx_queue tr tm->when retrnsmt   uid  timeout inode";

    // The proxy at 127.0.0.1:9090 (0x2382) and a client at 127.0.0.1:54321 (0xD431), as a little-endian kernel prints them.
    private static readonly IPEndPoint Proxy = new(IPAddress.Loopback, 9090);
    private static readonly IPEndPoint Client = new(IPAddress.Loopback, 54321);

    [Test]
    public async Task FindLinuxSocketInode_ClientEndListed_ReturnsItsInode()
    {
        // Arrange
        string[] table =
        [
            Header,
            "   0: 0100007F:2382 00000000:0000 0A 00000000:00000000 00:00000000 00000000  1000        0 40961 1 0000000000000000 100 0 0 10 0",
            "   1: 0100007F:2382 0100007F:D431 01 00000000:00000000 00:00000000 00000000  1000        0 40977 1 0000000000000000 20 4 30 10 -1",
            "   2: 0100007F:D431 0100007F:2382 01 00000000:00000000 00:00000000 00000000  1000        0 40976 1 0000000000000000 20 4 30 10 -1"
        ];

        // Act
        var inode = ClientProcessLookup.FindLinuxSocketInode(table, Client, Proxy, ipv6: false);

        // Assert
        await Assert.That(inode).IsEqualTo(40976UL);
    }

    [Test]
    public async Task FindLinuxSocketInode_DualStackClient_ReturnsInodeFromMappedAddresses()
    {
        // Arrange
        string[] table =
        [
            Header,
            "   0: 0000000000000000FFFF00000100007F:D431 0000000000000000FFFF00000100007F:2382 01 00000000:00000000 00:00000000 00000000  1000        0 51234 1 0000000000000000 20 4 30 10 -1"
        ];

        // Act
        var inode = ClientProcessLookup.FindLinuxSocketInode(table, Client, Proxy, ipv6: true);

        // Assert
        await Assert.That(inode).IsEqualTo(51234UL);
    }

    [Test]
    public async Task FindLinuxSocketInode_OnlyProxyEndOrClosedSocket_ReturnsNull()
    {
        // Arrange
        string[] table =
        [
            Header,
            "   0: 0100007F:2382 0100007F:D431 01 00000000:00000000 00:00000000 00000000  1000        0 40977 1 0000000000000000 20 4 30 10 -1",
            "   1: 0100007F:D431 0100007F:2382 06 00000000:00000000 03:00001770 00000000     0        0 0 3 0000000000000000"
        ];

        // Act
        var inode = ClientProcessLookup.FindLinuxSocketInode(table, Client, Proxy, ipv6: false);

        // Assert
        await Assert.That(inode).IsNull();
    }
}
