using System.Runtime.InteropServices;

namespace TaskMgrLite.Interop;

/// <summary>
/// iphlpapi 端口表声明。与 MetricsNative / DxCoreNative 一样按来源单独放一个文件，
/// 便于把 AF_*、表类型和行宽放在一起核对。
///
/// 行结构体没有完整定义：PortReader 按下面的行宽和固定偏移直接读非托管缓冲，
/// 改这些常量必须同步核对那边的偏移量。
/// </summary>
internal static class PortNative
{
    internal const int AfInet = 2;
    internal const int AfInet6 = 23;

    internal const int TcpTableOwnerPidAll = 5;
    internal const int UdpTableOwnerPid = 1;

    // MIB_TCPROW_OWNER_PID / MIB_TCP6ROW_OWNER_PID
    internal const int Tcp4RowSize = 24;
    internal const int Tcp6RowSize = 56;

    // MIB_UDPROW_OWNER_PID / MIB_UDP6ROW_OWNER_PID
    internal const int Udp4RowSize = 12;
    internal const int Udp6RowSize = 28;

    [DllImport("iphlpapi.dll", SetLastError = true)]
    internal static extern uint GetExtendedTcpTable(
        IntPtr pTcpTable,
        ref int pdwSize,
        [MarshalAs(UnmanagedType.Bool)] bool bOrder,
        int ulAf,
        int tableClass,
        uint reserved);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    internal static extern uint GetExtendedUdpTable(
        IntPtr pUdpTable,
        ref int pdwSize,
        [MarshalAs(UnmanagedType.Bool)] bool bOrder,
        int ulAf,
        int tableClass,
        uint reserved);
}
