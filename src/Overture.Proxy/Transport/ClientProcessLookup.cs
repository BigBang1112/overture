using System.Buffers;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Overture.Contracts.Captures;

namespace Overture.Proxy.Transport;

internal static partial class ClientProcessLookup
{
    private const uint WindowsAddressFamilyIpv4 = 2;
    private const uint TcpTableOwnerPidConnections = 4;
    private const uint ErrorInsufficientBuffer = 122;
    private const int WordsPerRow = 6;

    public static CapturedClientProcess? Resolve(Socket socket)
    {
        // The proxy listens on IPv4 loopback. The Windows table gives ownership of each side separately.
        if (!OperatingSystem.IsWindows() ||
            socket.RemoteEndPoint is not IPEndPoint { AddressFamily: AddressFamily.InterNetwork } client ||
            socket.LocalEndPoint is not IPEndPoint { AddressFamily: AddressFamily.InterNetwork } proxy ||
            !IPAddress.IsLoopback(client.Address))
        {
            return null;
        }

        var id = FindWindowsProcessId(client, proxy);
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
            // The process may have exited already, or Windows may not let us query its name.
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

    [LibraryImport("iphlpapi.dll")]
    private static unsafe partial uint GetExtendedTcpTable(
        uint* table, ref uint size, int order, uint family, uint tableClass, uint reserved);
}
