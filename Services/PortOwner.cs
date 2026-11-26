using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ComfyLauncher.Services;

internal enum PortStopResult
{
    Stopped,
    NotFound,
    Failed
}

internal static class PortOwner
{
    private const int AfInet = 2;
    private const int AfInet6 = 23;
    private const int TcpTableOwnerPidListener = 3;
    private const uint ErrorInsufficientBuffer = 122;

    public static PortStopResult TryStop(int port)
    {
        var processId = FindListener(port);
        if (processId is null)
            return PortStopResult.NotFound;
        if (processId == Environment.ProcessId)
            return PortStopResult.Failed;

        try
        {
            using var process = Process.GetProcessById(processId.Value);
            process.Kill(entireProcessTree: true);
            process.WaitForExit(3000);
            return PortStopResult.Stopped;
        }
        catch (ArgumentException)
        {
            return PortStopResult.NotFound;
        }
        catch (InvalidOperationException)
        {
            return PortStopResult.NotFound;
        }
        catch (Win32Exception)
        {
            return PortStopResult.Failed;
        }
    }

    public static int? FindListener(int port) => FindListener(port, AfInet) ?? FindListener(port, AfInet6);

    private static int? FindListener(int port, int family)
    {
        var size = 0;
        var result = GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, TcpTableOwnerPidListener, 0);
        if (result != ErrorInsufficientBuffer)
            return null;

        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            result = GetExtendedTcpTable(buffer, ref size, false, family, TcpTableOwnerPidListener, 0);
            if (result != 0)
                return null;

            var count = Marshal.ReadInt32(buffer);
            var row = IntPtr.Add(buffer, sizeof(int));
            var rowSize = family == AfInet
                ? Marshal.SizeOf<MibTcpRowOwnerPid>()
                : Marshal.SizeOf<MibTcp6RowOwnerPid>();

            for (var i = 0; i < count; i++, row = IntPtr.Add(row, rowSize))
            {
                int localPort;
                uint owningProcess;
                if (family == AfInet)
                {
                    var entry = Marshal.PtrToStructure<MibTcpRowOwnerPid>(row);
                    localPort = HostPort(entry.LocalPort);
                    owningProcess = entry.OwningPid;
                }
                else
                {
                    var entry = Marshal.PtrToStructure<MibTcp6RowOwnerPid>(row);
                    localPort = HostPort(entry.LocalPort);
                    owningProcess = entry.OwningPid;
                }

                if (localPort == port)
                    return (int)owningProcess;
            }

            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static int HostPort(uint networkPort)
    {
        var value = (int)networkPort;
        return ((value & 0xFF) << 8) | ((value >> 8) & 0xFF);
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(
        IntPtr tcpTable, ref int size, bool order, int addressFamily, int tableClass, uint reserved);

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

    [StructLayout(LayoutKind.Sequential)]
    private struct MibTcp6RowOwnerPid
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] LocalAddr;
        public uint LocalScopeId;
        public uint LocalPort;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] RemoteAddr;
        public uint RemoteScopeId;
        public uint RemotePort;
        public uint State;
        public uint OwningPid;
    }
}
