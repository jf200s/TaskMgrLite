using System.Runtime.InteropServices;
using TaskMgrLite.Interop;

namespace TaskMgrLite.Core;

/// <summary>
/// 一条原始条目。NamePointer 指向枚举器内部缓冲，只在下一次 SampleRaw 之前有效。
/// 采集线程按 PID+CreateTime 复用已缓存的字符串，所以正常情况下不需要 materialize。
/// </summary>
public readonly record struct RawProcessEntry(
    uint Pid,
    uint ParentPid,
    long CreateTime,
    long UserTime,
    long KernelTime,
    long WorkingSetPrivate,
    long WorkingSet,
    uint HandleCount,
    uint ThreadCount,
    nint NamePointer,
    int NameByteLength)
{
    public long CpuTime100ns => UserTime + KernelTime;
}

/// <summary>
/// 单次 NtQuerySystemInformation(SystemProcessInformation) 采样。
///
/// 1. 缓冲区跨调用复用，只在 STATUS_INFO_LENGTH_MISMATCH 时增长；
/// 2. 解析用 unsafe 按偏移直读，不 Marshal.PtrToStructure，不做结构体拷贝；
/// 3. 结果写进复用的 RawProcessEntry[]，本方法不分配任何托管对象；
/// 4. 增长/查询失败路径都不会丢缓冲。
/// </summary>
public sealed unsafe class ProcessEnumerator : IDisposable
{
    private const int InitialCapacity = 1 << 20;   // 1 MiB
    private const int MaxCapacity = 64 << 20;      // 64 MiB
    private const int MaxGrowAttempts = 16;

    // ---- SYSTEM_PROCESS_INFORMATION (x64 / ARM64) ----
    private const int OffNextEntryOffset = 0x00;
    private const int OffNumberOfThreads = 0x04;
    private const int OffWorkingSetPrivate = 0x08;
    private const int OffCreateTime = 0x20;
    private const int OffUserTime = 0x28;
    private const int OffKernelTime = 0x30;
    private const int OffImageNameLength = 0x38;
    private const int OffImageNameBuffer = 0x40;
    private const int OffUniqueProcessId = 0x50;
    private const int OffInheritedFromPid = 0x58;
    private const int OffHandleCount = 0x60;
    private const int OffWorkingSetSize = 0x90;

    // x64 / ARM64 SYSTEM_PROCESS_INFORMATION 固定头到最后一个计数字段。
    // 任何要读取的偏移都必须落在 [p, p + HeaderSize) 内。
    internal const int HeaderSize = 0x100;

    private IntPtr _buffer;
    private int _capacity;
    private RawProcessEntry[] _entries = new RawProcessEntry[1024];
    private bool _disposed;

    public ProcessEnumerator(int initialCapacity = InitialCapacity)
    {
        if (!Environment.Is64BitProcess)
            throw new PlatformNotSupportedException("只实现了 64 位结构布局（x64 / ARM64）。");

        _capacity = Math.Max(initialCapacity, 4096);
        _buffer = Marshal.AllocHGlobal(_capacity);
    }

    public int Capacity => _capacity;

    /// <summary>
    /// 采样一次。entries 是内部复用数组，只在下一次调用前有效。
    /// </summary>
    public bool SampleRaw(out RawProcessEntry[] entries, out int count, out uint status)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        status = QueryWithRetry(out int writtenLength);

        if (status != NativeMethods.STATUS_SUCCESS ||
            !TryParseInto(_buffer, writtenLength, ref _entries, out count))
        {
            if (status == NativeMethods.STATUS_SUCCESS)
                status = NativeMethods.STATUS_INVALID_PARAMETER;

            entries = _entries;
            count = 0;
            return false;
        }

        entries = _entries;
        return true;
    }

    private uint QueryWithRetry(out int writtenLength)
    {
        uint status = 0;
        writtenLength = 0;

        for (int attempt = 0; attempt < MaxGrowAttempts; attempt++)
        {
            status = NativeMethods.NtQuerySystemInformation(
                NativeMethods.SystemProcessInformation,
                _buffer,
                _capacity,
                out int returnLength);

            if (status == NativeMethods.STATUS_SUCCESS)
            {
                if (returnLength < HeaderSize || returnLength > _capacity)
                    return NativeMethods.STATUS_INVALID_PARAMETER;

                writtenLength = returnLength;
                return status;
            }

            bool canGrow =
                status == NativeMethods.STATUS_INFO_LENGTH_MISMATCH ||
                status == NativeMethods.STATUS_BUFFER_TOO_SMALL ||
                status == NativeMethods.STATUS_BUFFER_OVERFLOW;

            if (!canGrow)
                return status;

            int target = Math.Max(returnLength, _capacity * 2);
            if (target <= _capacity) target = _capacity * 2;
            if (target > MaxCapacity) return status;

            // 先分配后释放：新分配失败时旧缓冲区仍然有效
            IntPtr grown = Marshal.AllocHGlobal(target);
            IntPtr old = _buffer;
            _buffer = grown;
            _capacity = target;
            Marshal.FreeHGlobal(old);
        }

        return status;
    }

    /// <summary>
    /// 全项目唯一的 unsafe 解析入口，writtenLength 必须是内核本次实际写入的字节数（不是缓冲容量）。
    /// 只接受 nextOffset == 0 正常收尾的完整链；任何截断、奇数名称长度、未对齐或越界偏移都整帧判失败，
    /// 由调用方保留上一份好快照，避免把半截进程表当成成功帧发布。
    /// </summary>
    internal static unsafe bool TryParseInto(
        IntPtr buffer,
        int writtenLength,
        ref RawProcessEntry[] entries,
        out int count)
    {
        count = 0;
        if (buffer == IntPtr.Zero || writtenLength < HeaderSize)
            return false;

        ulong baseAddress = (ulong)buffer;
        long offset = 0;

        while (offset < writtenLength)
        {
            if (writtenLength - offset < HeaderSize)
                return false;

            byte* p = (byte*)buffer + offset;

            uint nextOffset = *(uint*)(p + OffNextEntryOffset);
            int nameByteLength = *(ushort*)(p + OffImageNameLength);
            nint namePointer = *(nint*)(p + OffImageNameBuffer);

            if ((nameByteLength & 1) != 0)
                return false;

            if (nameByteLength > 0)
            {
                ulong address = (ulong)namePointer;
                if (address < baseAddress)
                    return false;

                ulong delta = address - baseAddress;
                if (delta > (ulong)writtenLength || (ulong)nameByteLength > (ulong)writtenLength - delta)
                    return false;
            }
            else
            {
                namePointer = IntPtr.Zero;
            }

            if (nextOffset != 0 &&
                (nextOffset < HeaderSize || (nextOffset & 7) != 0 || nextOffset > writtenLength - offset))
            {
                return false;
            }

            if (count == entries.Length)
                Array.Resize(ref entries, Math.Max(16, entries.Length * 2));

            entries[count++] = new RawProcessEntry(
                Pid: (uint)(*(nint*)(p + OffUniqueProcessId)),
                ParentPid: (uint)(*(nint*)(p + OffInheritedFromPid)),
                CreateTime: *(long*)(p + OffCreateTime),
                UserTime: *(long*)(p + OffUserTime),
                KernelTime: *(long*)(p + OffKernelTime),
                WorkingSetPrivate: *(long*)(p + OffWorkingSetPrivate),
                WorkingSet: *(long*)(p + OffWorkingSetSize),
                HandleCount: *(uint*)(p + OffHandleCount),
                ThreadCount: *(uint*)(p + OffNumberOfThreads),
                NamePointer: namePointer,
                NameByteLength: nameByteLength);

            if (nextOffset == 0)
                return true;

            offset += nextOffset;
        }

        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_buffer != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_buffer);
            _buffer = IntPtr.Zero;
        }
        _capacity = 0;
    }
}
