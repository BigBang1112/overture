using System.Buffers;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Enumeration;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Unicode;
using Overture.Contracts.Captures;

namespace Overture.Proxy.Transport;

internal static partial class ClientProcessLookup
{
    private const uint WindowsAddressFamilyIpv4 = 2;
    private const uint TcpTableOwnerPidConnections = 4;
    private const uint ErrorInsufficientBuffer = 122;
    private const int WordsPerRow = 6;

    // Descriptors of other users' processes can't be read, so those are skipped rather than failing the lookup.
    private static readonly EnumerationOptions LinuxProcFolders = new() { IgnoreInaccessible = true, AttributesToSkip = 0 };

    public static CapturedClientProcess? Resolve(Socket socket)
    {
        // The proxy listens on IPv4 loopback, so the client's end of the connection is in the system's table too.
        if (socket.RemoteEndPoint is not IPEndPoint { AddressFamily: AddressFamily.InterNetwork } client ||
            socket.LocalEndPoint is not IPEndPoint { AddressFamily: AddressFamily.InterNetwork } proxy ||
            !IPAddress.IsLoopback(client.Address))
        {
            return null;
        }

        var id = OperatingSystem.IsWindows() ? FindWindowsProcessId(client, proxy)
            : OperatingSystem.IsLinux() ? FindLinuxProcessId(client, proxy)
            : null;
        if (id is null)
        {
            return null;
        }

        try
        {
            using var process = Process.GetProcessById(id.Value);
            return new CapturedClientProcess(id.Value, process.ProcessName);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception)
        {
            // The process may have exited already, or the system may not let us query its name.
            return new CapturedClientProcess(id.Value, null);
        }
    }

    private static unsafe int? FindWindowsProcessId(IPEndPoint client, IPEndPoint proxy)
    {
        var words = 1024;
        // Retry if the table grows between sizing it and reading it, but never hold up a client indefinitely.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var table = ArrayPool<uint>.Shared.Rent(words);
            try
            {
                var bytes = (uint)table.Length * sizeof(uint);
                uint result;
                fixed (uint* buffer = table)
                {
                    result = GetExtendedTcpTable(buffer, ref bytes, 0, WindowsAddressFamilyIpv4, TcpTableOwnerPidConnections, 0);
                }

                if (result == 0)
                {
                    return FindClientRow(table, client, proxy);
                }

                if (result != ErrorInsufficientBuffer)
                {
                    return null;
                }

                // Round up even if the required size is not a multiple of a DWORD.
                words = (int)((bytes + (ulong)sizeof(uint) - 1) / sizeof(uint));
            }
            finally
            {
                ArrayPool<uint>.Shared.Return(table);
            }
        }

        return null;
    }

    private static int? FindClientRow(ReadOnlySpan<uint> table, IPEndPoint client, IPEndPoint proxy)
    {
        var clientAddress = BinaryPrimitives.ReadUInt32LittleEndian(client.Address.GetAddressBytes());
        var proxyAddress = BinaryPrimitives.ReadUInt32LittleEndian(proxy.Address.GetAddressBytes());
        var clientPort = BinaryPrimitives.ReverseEndianness((ushort)client.Port);
        var proxyPort = BinaryPrimitives.ReverseEndianness((ushort)proxy.Port);
        var rowCount = table[0];
        if (rowCount > (table.Length - 1) / WordsPerRow)
        {
            return null;
        }

        for (var index = 0; index < rowCount; index++)
        {
            // MIB_TCPROW_OWNER_PID: state, local address/port, remote address/port, owning PID.
            var row = table.Slice(1 + index * WordsPerRow, WordsPerRow);
            if (row[1] == clientAddress && (ushort)row[2] == clientPort &&
                row[3] == proxyAddress && (ushort)row[4] == proxyPort &&
                row[5] is > 0 and <= int.MaxValue)
            {
                return (int)row[5];
            }
        }

        return null;
    }

    private static int? FindLinuxProcessId(IPEndPoint client, IPEndPoint proxy)
    {
        try
        {
            // A dual-stack client socket is listed in the IPv6 table, with the IPv4 addresses mapped.
            var inode = FindLinuxSocketInode(File.ReadLines("/proc/net/tcp"), client, proxy, ipv6: false) ??
                FindLinuxSocketInode(File.ReadLines("/proc/net/tcp6"), client, proxy, ipv6: true);
            return inode is null ? null : FindLinuxSocketOwner(inode.Value);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Some sandboxes hide /proc, and a kernel without IPv6 has no tcp6 table.
            return null;
        }
    }

    /// <summary>Finds the inode of the client's socket in the text of /proc/net/tcp or /proc/net/tcp6.</summary>
    internal static ulong? FindLinuxSocketInode(IEnumerable<string> table, IPEndPoint client, IPEndPoint proxy, bool ipv6)
    {
        var clientText = LinuxTableEndpoint(client, ipv6);
        var proxyText = LinuxTableEndpoint(proxy, ipv6);
        foreach (var line in table)
        {
            if (!line.Contains(clientText, StringComparison.Ordinal))
            {
                continue;
            }

            // Slot, local address, remote address, state, queues, timer, retransmits, uid, timeout, inode, ...
            var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length > 9 && fields[1] == clientText && fields[2] == proxyText &&
                ulong.TryParse(fields[9], NumberStyles.None, CultureInfo.InvariantCulture, out var inode) &&
                inode > 0)
            {
                return inode;
            }
        }

        // Not found, or the socket is already closed: the kernel lists those with inode 0.
        return null;
    }

    private static string LinuxTableEndpoint(IPEndPoint endpoint, bool ipv6)
    {
        // The kernel prints each 32-bit word of the address in host byte order, then the port as a number.
        var address = (ipv6 ? endpoint.Address.MapToIPv6() : endpoint.Address).GetAddressBytes();
        var text = new StringBuilder();
        for (var offset = 0; offset < address.Length; offset += sizeof(uint))
        {
            text.Append(CultureInfo.InvariantCulture, $"{BitConverter.ToUInt32(address, offset):X8}");
        }

        return text.Append(CultureInfo.InvariantCulture, $":{endpoint.Port:X4}").ToString();
    }

    private static int? FindLinuxSocketOwner(ulong inode)
    {
        // Every open descriptor of a socket links to "socket:[inode]".
        var target = Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"socket:[{inode}]"));
        var processes = new FileSystemEnumerable<int>(
            "/proc",
            (ref entry) => int.Parse(entry.FileName, NumberStyles.None, CultureInfo.InvariantCulture),
            LinuxProcFolders)
        {
            ShouldIncludePredicate = (ref entry) =>
                entry.IsDirectory && int.TryParse(entry.FileName, NumberStyles.None, CultureInfo.InvariantCulture, out _)
        };

        foreach (var id in processes)
        {
            if (OwnsLinuxSocket(id, target))
            {
                return id;
            }
        }

        return null;
    }

    private static bool OwnsLinuxSocket(int id, byte[] target)
    {
        var descriptors = new FileSystemEnumerable<bool>(
            string.Create(CultureInfo.InvariantCulture, $"/proc/{id}/fd"), (ref _) => true, LinuxProcFolders)
        {
            ShouldIncludePredicate = (ref entry) => LinksTo(id, entry.FileName, target)
        };

        try
        {
            return descriptors.Any();
        }
        catch (IOException)
        {
            // The process exited while we looked.
            return false;
        }
    }

    private static unsafe bool LinksTo(int id, ReadOnlySpan<char> descriptor, ReadOnlySpan<byte> target)
    {
        // Reads the link without allocating: a desktop can have tens of thousands of descriptors open.
        Span<byte> path = stackalloc byte[64];
        Span<byte> link = stackalloc byte[64];
        if (!Utf8.TryWrite(path, CultureInfo.InvariantCulture, $"/proc/{id}/fd/{descriptor}\0", out _))
        {
            return false;
        }

        nint length;
        fixed (byte* pathBytes = path)
        fixed (byte* linkBytes = link)
        {
            length = ReadLink(pathBytes, linkBytes, (nuint)link.Length);
        }

        return length == target.Length && link[..(int)length].SequenceEqual(target);
    }

    [LibraryImport("libc", EntryPoint = "readlink")]
    private static unsafe partial nint ReadLink(byte* path, byte* buffer, nuint size);

    [LibraryImport("iphlpapi.dll")]
    private static unsafe partial uint GetExtendedTcpTable(
        uint* table, ref uint size, int order, uint family, uint tableClass, uint reserved);
}
