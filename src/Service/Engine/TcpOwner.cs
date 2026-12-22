using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace AutodeployVspc.Service.Engine;

/// <summary>
/// Which process listens on a loopback TCP port (IP Helper GetExtendedTcpTable). The plugin checks
/// that the listener on the engine's port is the engine it started before it sends the engine's
/// password: another local process that grabbed the port in between gets nothing.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class TcpOwner
{
    private const int AfInet = 2;
    private const int TcpTableOwnerPidListener = 3;

    /// <summary>The process id listening on 127.0.0.1:<paramref name="port"/>, or null when none.</summary>
    public static int? ListenerPid(int port)
    {
        var size = 0;
        _ = GetExtendedTcpTable(IntPtr.Zero, ref size, false, AfInet, TcpTableOwnerPidListener, 0);
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buffer, ref size, false, AfInet, TcpTableOwnerPidListener, 0) != 0) return null;
            var count = Marshal.ReadInt32(buffer);
            var rowSize = Marshal.SizeOf<MibTcpRowOwnerPid>();
            for (var i = 0; i < count; i++)
            {
                var row = Marshal.PtrToStructure<MibTcpRowOwnerPid>(buffer + 4 + i * rowSize);
                var rowPort = (int)(((row.LocalPort & 0xFF) << 8) | ((row.LocalPort >> 8) & 0xFF));
                var address = new IPAddress(row.LocalAddr);
                if (rowPort == port && (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any))) return (int)row.OwningPid;
            }
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MibTcpRowOwnerPid
    {
        public uint State;
        public uint LocalAddr;
        public uint LocalPort;
        public uint RemoteAddr;
        public uint RemotePort;
        public uint OwningPid;
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int addressFamily, int tableClass, uint reserved);
}
