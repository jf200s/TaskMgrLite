using System.Net;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using TaskMgrLite.Interop;

namespace TaskMgrLite.Core;

/// <summary>
/// 读取 TCP/UDP 的 IPv4 / IPv6 四张 owner-PID 表。
///
/// 只有 ReadAll()：全系统端口，供独立的网络端口视图按需轮询。
/// 这里不会在任何进程采集路径上被调用。
/// </summary>
public static class PortReader
{
    private const uint NoError = 0;

    private const int MaxTableBytes = 64 * 1024 * 1024;

    // 端口视图按配置间隔轮询（默认 2Hz）。每张表的日志只在失败签名变化时写一条，
    // 否则某张表持续被拒绝/出错会把 run.log 刷满（它还会镜像到程序目录）。
    // 轮询是串行的，状态只在这里，不引入锁。
    private static readonly PortTableFailureLog TableLog = new();

    /// <summary>
    /// 读取全系统所有 TCP/UDP IPv4/IPv6 端口。
    /// 结果按 协议 → 本地端点 → 远程端点 → PID 排序，保证同一组端口在
    /// 多次采样间顺序稳定，让 UI Diff 只处理真正的增删。
    /// </summary>
    public static PortQueryResult ReadAll() => ReadCore();

    /// <summary>
    /// 用合成的非托管表缓冲调用生产解析器，供自检验证四种原生行布局。
    /// 该入口只供测试工程使用，不参与真实端口轮询。
    /// </summary>
    internal static PortQueryResult ParseForDiagnostics(byte[] buffer, bool tcp, int family)
    {
        ArgumentNullException.ThrowIfNull(buffer);

        if (buffer.Length == 0)
            return new PortQueryResult(Array.Empty<PortEntry>(), PortQueryStatus.Error);

        IntPtr native = Marshal.AllocHGlobal(buffer.Length);
        try
        {
            Marshal.Copy(buffer, 0, native, buffer.Length);
            TableResult parsed = Parse(native, buffer.Length, tcp, family);
            return new PortQueryResult(parsed.Entries, parsed.Status);
        }
        finally
        {
            Marshal.FreeHGlobal(native);
        }
    }

    private static PortQueryResult ReadCore()
    {
        var entries = new List<PortEntry>(2048);
        bool denied = false;
        bool error = false;

        ReadOne(tcp: true, PortNative.AfInet, entries, ref denied, ref error);
        ReadOne(tcp: true, PortNative.AfInet6, entries, ref denied, ref error);
        ReadOne(tcp: false, PortNative.AfInet, entries, ref denied, ref error);
        ReadOne(tcp: false, PortNative.AfInet6, entries, ref denied, ref error);

        // 稳定顺序：Diff 只关心协议/端点/PID，排序键也保持一致。
        entries.Sort(static (a, b) =>
        {
            int byProtocol = string.CompareOrdinal(a.Protocol, b.Protocol);
            if (byProtocol != 0) return byProtocol;

            int byLocal = string.CompareOrdinal(a.LocalEndpoint, b.LocalEndpoint);
            if (byLocal != 0) return byLocal;

            int byRemote = string.CompareOrdinal(a.RemoteEndpoint, b.RemoteEndpoint);
            if (byRemote != 0) return byRemote;

            return a.Pid.CompareTo(b.Pid);
        });

        PortEntry[] result = entries.ToArray();
        PortQueryStatus status = ResolveStatus(result.Length, denied, error);

        return new PortQueryResult(result, status);
    }

    /// <summary>
    /// 聚合四张表的结果。零行时 Error 优先于 AccessDenied：只要有一张表真的读失败，
    /// 就不能把整个视图说成“无权限”，否则真正的错误会被盖掉。
    /// 抽成纯函数便于自检。
    /// </summary>
    internal static PortQueryStatus ResolveStatus(int count, bool denied, bool error)
    {
        if (count > 0)
            return denied || error ? PortQueryStatus.Partial : PortQueryStatus.Ok;

        if (error) return PortQueryStatus.Error;
        return denied ? PortQueryStatus.AccessDenied : PortQueryStatus.NoData;
    }

    private static void ReadOne(
        bool tcp,
        int family,
        List<PortEntry> output,
        ref bool denied,
        ref bool error)
    {
        int index = TableIndex(tcp, family);
        string label = TableLabel(tcp, family);

        try
        {
            TableResult table = ReadTable(tcp, family);
            if (table.Entries.Length > 0)
                output.AddRange(table.Entries);

            if (table.Status == PortQueryStatus.AccessDenied)
                denied = true;
            else if (table.Status == PortQueryStatus.Error)
                error = true;

            PortLogAction action = TableLog.Observe(index, table.Signature);
            if (action == PortLogAction.Failure)
                Log.WriteLine($"[port] {label} {FailureText(table.Failure, table.ErrorCode)}");
            else if (action == PortLogAction.Recovery)
                Log.WriteLine($"[port] {label} 读取恢复");
        }
        catch (Exception ex)
        {
            // 网络表属于不可信非托管数据；单张表失败不影响其它表。
            error = true;

            // 异常没有 Win32 错误码，用异常类型身份做签名：同一种异常只记一次。
            long signature = TableFailureSignature.Of(
                TableFailure.Exception, (uint)RuntimeHelpers.GetHashCode(ex.GetType()));
            if (TableLog.Observe(index, signature) == PortLogAction.Failure)
                Log.WriteLine($"[port] {label} 解析异常 {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static string TableLabel(bool tcp, int family) =>
        (tcp ? "TCP" : "UDP") + (family == PortNative.AfInet6 ? "6" : "4");

    /// <summary>四张表在日志状态里的槽位：TCP4/TCP6/UDP4/UDP6。</summary>
    private static int TableIndex(bool tcp, int family) =>
        (tcp ? 0 : 2) + (family == PortNative.AfInet6 ? 1 : 0);

    private static string FailureText(TableFailure failure, uint errorCode) => failure switch
    {
        TableFailure.AccessDenied => $"读取被拒绝 win32={errorCode}",
        TableFailure.Win32 => $"读取失败 win32={errorCode}",
        TableFailure.SizeTooLarge => "读取失败 表大小超过上限",
        TableFailure.RetrySizeBad => "读取失败 重试后表大小异常",
        TableFailure.RetryExhausted => "读取失败 重试次数用尽",
        TableFailure.BufferTooSmall => "读取失败 缓冲区过小",
        TableFailure.RowCountExceeds => "读取失败 行数超出缓冲区",
        TableFailure.RowOutOfBounds => "读取失败 行越界",
        _ => "读取失败"
    };

    private static TableResult ReadTable(bool tcp, int family)
    {
        int size = 0;
        uint code = Call(tcp, IntPtr.Zero, ref size, family);

        if (code != NoError && code != NativeMethods.ERROR_INSUFFICIENT_BUFFER)
            return FromError(code);

        if (size <= 0)
            return new TableResult(Array.Empty<PortEntry>(), PortQueryStatus.NoData);

        if (size > MaxTableBytes)
            return new TableResult(Array.Empty<PortEntry>(), PortQueryStatus.Error, TableFailure.SizeTooLarge);

        for (int attempt = 0; attempt < 3; attempt++)
        {
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                int actual = size;
                code = Call(tcp, buffer, ref actual, family);

                if (code == NativeMethods.ERROR_INSUFFICIENT_BUFFER)
                {
                    // 表在两次调用之间增长：释放后按新大小重试。
                    size = actual;
                    if (size <= 0 || size > MaxTableBytes)
                        return new TableResult(Array.Empty<PortEntry>(), PortQueryStatus.Error, TableFailure.RetrySizeBad);
                    continue;
                }

                if (code != NoError)
                    return FromError(code);

                return Parse(buffer, actual, tcp, family);
            }
            finally
            {
                // 所有路径都必须释放，包括解析抛异常。
                Marshal.FreeHGlobal(buffer);
            }
        }

        return new TableResult(Array.Empty<PortEntry>(), PortQueryStatus.Error, TableFailure.RetryExhausted);
    }

    private static uint Call(bool tcp, IntPtr table, ref int size, int family)
    {
        return tcp
            ? PortNative.GetExtendedTcpTable(table, ref size, false, family, PortNative.TcpTableOwnerPidAll, 0)
            : PortNative.GetExtendedUdpTable(table, ref size, false, family, PortNative.UdpTableOwnerPid, 0);
    }

    private static TableResult FromError(uint code) =>
        code == NativeMethods.ERROR_ACCESS_DENIED
            ? new TableResult(
                Array.Empty<PortEntry>(), PortQueryStatus.AccessDenied, TableFailure.AccessDenied, code)
            : new TableResult(
                Array.Empty<PortEntry>(), PortQueryStatus.Error, TableFailure.Win32, code);

    private static TableResult Parse(
        IntPtr buffer,
        int size,
        bool tcp,
        int family)
    {
        if (size < 4)
            return new TableResult(Array.Empty<PortEntry>(), PortQueryStatus.Error, TableFailure.BufferTooSmall);

        uint count = (uint)Marshal.ReadInt32(buffer, 0);
        bool ipv6 = family == PortNative.AfInet6;
        int rowSize = tcp
            ? (ipv6 ? PortNative.Tcp6RowSize : PortNative.Tcp4RowSize)
            : (ipv6 ? PortNative.Udp6RowSize : PortNative.Udp4RowSize);

        int maxRows = (size - 4) / rowSize;
        if (count > (uint)maxRows)
            return new TableResult(Array.Empty<PortEntry>(), PortQueryStatus.Error, TableFailure.RowCountExceeds);

        // 全表模式下条目可能上千，先按表大小估个容量，减少 List 扩容。
        int capacity = (int)Math.Min((long)count, 8192L);
        var entries = new List<PortEntry>(capacity);

        for (uint i = 0; i < count; i++)
        {
            int offset = 4 + (int)i * rowSize;
            if (offset < 4 || offset + rowSize > size)
                return new TableResult(Array.Empty<PortEntry>(), PortQueryStatus.Error, TableFailure.RowOutOfBounds);

            uint ownerPid = ReadOwnerPid(buffer, offset, tcp, ipv6);

            entries.Add(tcp
                ? ReadTcpRow(buffer, offset, ipv6, ownerPid)
                : ReadUdpRow(buffer, offset, ipv6, ownerPid));
        }

        return new TableResult(
            entries.ToArray(),
            entries.Count > 0 ? PortQueryStatus.Ok : PortQueryStatus.NoData);
    }

    private static uint ReadOwnerPid(IntPtr buffer, int offset, bool tcp, bool ipv6)
    {
        return tcp
            ? (uint)Marshal.ReadInt32(buffer, offset + (ipv6 ? 52 : 20))
            : (uint)Marshal.ReadInt32(buffer, offset + (ipv6 ? 24 : 8));
    }

    private static PortEntry ReadTcpRow(IntPtr buffer, int offset, bool ipv6, uint pid)
    {
        if (!ipv6)
        {
            uint state = (uint)Marshal.ReadInt32(buffer, offset);
            string local = FormatV4(buffer, offset + 4);
            ushort localPort = ReadPort(buffer, offset + 8);
            string remote = FormatV4(buffer, offset + 12);
            ushort remotePort = ReadPort(buffer, offset + 16);

            return new PortEntry(
                "TCP4",
                FormatEndpoint(local, localPort, ipv6: false),
                FormatEndpoint(remote, remotePort, ipv6: false),
                TcpState(state),
                pid,
                localPort,
                remotePort);
        }

        uint localScope = (uint)Marshal.ReadInt32(buffer, offset + 16);
        string local6 = FormatV6(buffer, offset, localScope);
        ushort localPort6 = ReadPort(buffer, offset + 20);
        uint remoteScope = (uint)Marshal.ReadInt32(buffer, offset + 40);
        string remote6 = FormatV6(buffer, offset + 24, remoteScope);
        ushort remotePort6 = ReadPort(buffer, offset + 44);
        uint state6 = (uint)Marshal.ReadInt32(buffer, offset + 48);

        return new PortEntry(
            "TCP6",
            FormatEndpoint(local6, localPort6, ipv6: true),
            FormatEndpoint(remote6, remotePort6, ipv6: true),
            TcpState(state6),
            pid,
            localPort6,
            remotePort6);
    }

    private static PortEntry ReadUdpRow(IntPtr buffer, int offset, bool ipv6, uint pid)
    {
        if (!ipv6)
        {
            string local = FormatV4(buffer, offset);
            ushort localPort = ReadPort(buffer, offset + 4);
            return new PortEntry(
                "UDP4",
                FormatEndpoint(local, localPort, ipv6: false),
                "—",
                "—",
                pid,
                localPort,
                0);
        }

        uint scope = (uint)Marshal.ReadInt32(buffer, offset + 16);
        string local6 = FormatV6(buffer, offset, scope);
        ushort localPort6 = ReadPort(buffer, offset + 20);
        return new PortEntry(
            "UDP6",
            FormatEndpoint(local6, localPort6, ipv6: true),
            "—",
            "—",
            pid,
            localPort6,
            0);
    }

    private static ushort ReadPort(IntPtr buffer, int offset)
    {
        // dwLocalPort / dwRemotePort 的低 16 位是网络字节序。
        uint raw = (uint)Marshal.ReadInt32(buffer, offset);
        return (ushort)(((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF));
    }

    private static string FormatV4(IntPtr buffer, int offset)
    {
        byte[] bytes = new byte[4];
        Marshal.Copy(IntPtr.Add(buffer, offset), bytes, 0, 4);
        return new IPAddress(bytes).ToString();
    }

    private static string FormatV6(IntPtr buffer, int offset, uint scopeId)
    {
        byte[] bytes = new byte[16];
        Marshal.Copy(IntPtr.Add(buffer, offset), bytes, 0, 16);
        return new IPAddress(bytes, scopeId).ToString();
    }

    private static string FormatEndpoint(string address, ushort port, bool ipv6) =>
        ipv6 ? $"[{address}]:{port}" : $"{address}:{port}";

    private static string TcpState(uint state) => state switch
    {
        1 => "CLOSED",
        2 => "LISTEN",
        3 => "SYN_SENT",
        4 => "SYN_RCVD",
        5 => "ESTABLISHED",
        6 => "FIN_WAIT1",
        7 => "FIN_WAIT2",
        8 => "CLOSE_WAIT",
        9 => "CLOSING",
        10 => "LAST_ACK",
        11 => "TIME_WAIT",
        12 => "DELETE_TCB",
        _ => state.ToString()
    };

    /// <summary>
    /// 单张表的读取结果。Failure + ErrorCode 既用于日志文案，也组成失败签名，
    /// 让同一张表的同一种失败只记一次日志。
    /// </summary>
    private readonly record struct TableResult(
        PortEntry[] Entries,
        PortQueryStatus Status,
        TableFailure Failure = TableFailure.None,
        uint ErrorCode = 0)
    {
        /// <summary>0 表示正常；否则是「失败种类 + 错误码」。不需要日志时保持 0。</summary>
        public long Signature => Failure == TableFailure.None
            ? 0
            : TableFailureSignature.Of(Failure, ErrorCode);
    }
}

/// <summary>
/// 单张端口表的失败种类。数值参与日志签名，只增不改；None 必须保持 0。
/// </summary>
internal enum TableFailure
{
    None = 0,
    AccessDenied,
    Win32,
    Exception,
    SizeTooLarge,
    RetrySizeBad,
    RetryExhausted,
    BufferTooSmall,
    RowCountExceeds,
    RowOutOfBounds
}

internal static class TableFailureSignature
{
    /// <summary>失败种类占高 32 位、错误码/原因占低 32 位，0 留给“正常”。</summary>
    public static long Of(TableFailure failure, uint code) =>
        failure == TableFailure.None ? 0 : ((long)failure << 32) | code;
}

internal enum PortLogAction
{
    None,
    Failure,
    Recovery
}

/// <summary>
/// 端口表失败日志的状态机：每张表记住上一次的失败签名，签名变了才返回需要写日志，
/// 从失败恢复为正常时返回一次 Recovery。端口视图按配置间隔轮询（默认 2Hz），签名不变时完全不写日志。
///
/// 每次观察只用一次 Interlocked.Exchange 更新一个 long：不加锁、不分配对象。
/// 正常只有轮询线程一个使用者，Interlocked 只是防止意外并发时状态撕裂。
/// </summary>
internal sealed class PortTableFailureLog
{
    private readonly long[] _lastSignature;

    public PortTableFailureLog(int tableCount = 4) => _lastSignature = new long[tableCount];

    public PortLogAction Observe(int tableIndex, long signature)
    {
        long previous = Interlocked.Exchange(ref _lastSignature[tableIndex], signature);

        if (signature == previous) return PortLogAction.None;
        return signature == 0 ? PortLogAction.Recovery : PortLogAction.Failure;
    }
}
