using System.Diagnostics;
using System.Runtime.InteropServices;
using TaskMgrLite.Interop;

namespace TaskMgrLite.Core;

/// <summary>
/// 全系统磁盘读写吞吐，来自 NtQuerySystemInformation(SystemPerformanceInformation)。
///
/// 读取的是 I/O 管理器累计的 IoReadTransferCount / IoWriteTransferCount，
/// 两次采样差值除以墙钟时间。它是“系统总 I/O”口径，包含所有设备，
/// 不是单块物理磁盘的磁头吞吐；默认权限下这是最轻的可用来源。
///
/// 缓冲在构造时分配一次，之后跨 tick 复用；首次采样只建立基线。
///
/// 这是未文档化结构：偏移随 Windows 构建变化是已知风险（见
/// docs/perf-api-selection.md §9）。两层哨兵防止“状态码成功但字段已经
/// 错位”这种静默错误：
///   1. 长度哨兵——NtQuerySystemInformation 的 returnLength 必须覆盖到
///      WriteOffset 字段末尾，否则缓冲区本身就不够放下要读的字段；
///   2. 值域哨兵——换算出的瞬时速率必须落在物理可能范围内，哪怕长度和
///      状态都通过，字段也可能悄悄挪了位置，只有长度检查接不住这种情况。
/// 任一哨兵失败都不抛异常，只把这一帧标记无效，UI 侧回退到“—”。
/// </summary>
internal sealed class SystemDiskReader : IDisposable
{
    private const int BufferSize = 4096;
    private const int ReadOffset = 0x08;
    private const int WriteOffset = 0x10;

    /// <summary>
    /// 两个字段里最靠后的 WriteOffset 必须完整落在 returnLength 内，
    /// 否则这次返回的缓冲区连声称要读的字段都放不下，直接判定不可信。
    /// </summary>
    internal const int MinReturnLength = WriteOffset + sizeof(long);

    /// <summary>
    /// 瞬时速率哨兵。消费级 NVMe / PCIe 5.0 的理论上限在几十 GB/s 量级，
    /// 100GB/s 留了一倍以上余量；换算出的速率超过这个数不是真的出现了
    /// 这么快的磁盘，而是偏移已经读到了别的字段。
    /// </summary>
    internal const double MaxPlausibleBytesPerSec = 100.0 * 1024 * 1024 * 1024;

    private IntPtr _buffer;
    private bool _hasBaseline;
    private long _lastTimestamp;
    private ulong _prevRead;
    private ulong _prevWrite;
    private bool _disposed;

    // 校验失败的节流日志：首次失败立即记录，持续失败后每 10 秒一条，
    // 恢复时记一条。单实例只在后台采集线程使用，不需要加锁。
    private EnumFailureLogPolicy _validationLog;

    public SystemDiskReader()
    {
        _buffer = Marshal.AllocHGlobal(BufferSize);
    }

    /// <summary>纯校验函数，供 --selftest 直接覆盖，不触发真实的 NtQuerySystemInformation。</summary>
    internal static bool HasSufficientLength(int returnLength) => returnLength >= MinReturnLength;

    /// <summary>纯校验函数，供 --selftest 直接覆盖；负值同样视为无效（偏移错位的另一种表现）。</summary>
    internal static bool IsPlausibleRate(double bytesPerSec) =>
        bytesPerSec >= 0 && bytesPerSec <= MaxPlausibleBytesPerSec;

    /// <summary>
    /// 采样一次。首次调用返回 false；之后的速率按“上次成功采样”到现在的
    /// 实际墙钟秒数归一化，单次 NtQuery 失败不会把下一次速率放大。
    /// </summary>
    public bool TrySample(long timestamp, out double readBytesPerSec, out double writeBytesPerSec)
    {
        readBytesPerSec = 0;
        writeBytesPerSec = 0;

        if (_disposed || _buffer == IntPtr.Zero)
            return false;

        uint status = MetricsNative.NtQuerySystemInformation(
            MetricsNative.SystemPerformanceInformation,
            _buffer,
            BufferSize,
            out int returnLength);

        if (status != MetricsNative.StatusSuccess)
        {
            LogValidationFailure(status, returnLength, outOfRange: false);
            return false;
        }

        if (!TryReadCounters(_buffer, returnLength, out long readRaw, out long writeRaw))
        {
            LogValidationFailure(status, returnLength, outOfRange: false);
            return false;
        }

        ulong read = readRaw > 0 ? (ulong)readRaw : 0;
        ulong write = writeRaw > 0 ? (ulong)writeRaw : 0;

        double seconds = _lastTimestamp == 0
            ? 0
            : (timestamp - _lastTimestamp) / (double)Stopwatch.Frequency;

        bool valid = _hasBaseline
                     && seconds > 0.001
                     && read >= _prevRead
                     && write >= _prevWrite;

        if (valid)
        {
            double candidateRead = (read - _prevRead) / seconds;
            double candidateWrite = (write - _prevWrite) / seconds;

            if (IsPlausibleRate(candidateRead) && IsPlausibleRate(candidateWrite))
            {
                readBytesPerSec = candidateRead;
                writeBytesPerSec = candidateWrite;

                if (_validationLog.OnSuccess())
                    Log.WriteLine("[disk] offset validation recovered");
            }
            else
            {
                // 长度和状态码都通过，但换算出的速率超出物理可能范围：
                // 字段已经挪位，不是真的出现了这么快的磁盘。
                valid = false;
                LogValidationFailure(status, returnLength, outOfRange: true);
            }
        }

        _prevRead = read;
        _prevWrite = write;
        _lastTimestamp = timestamp;
        _hasBaseline = true;
        return valid;
    }

    /// <summary>
    /// 读取两个累计计数器的原生偏移。生产采样和合成偏移自检共用这一入口，
    /// 这样字段偏移变化不会只被真机运行路径间接覆盖。
    /// </summary>
    internal static bool TryReadCounters(
        IntPtr buffer,
        int returnLength,
        out long read,
        out long write)
    {
        read = 0;
        write = 0;

        if (buffer == IntPtr.Zero || !HasSufficientLength(returnLength))
            return false;

        read = Marshal.ReadInt64(buffer, ReadOffset);
        write = Marshal.ReadInt64(buffer, WriteOffset);
        return true;
    }

    private void LogValidationFailure(uint status, int returnLength, bool outOfRange)
    {
        if (!_validationLog.ShouldLogFailure(Environment.TickCount64))
            return;

        Log.WriteLine(outOfRange
            ? $"[disk] offset validation failed: rate exceeds plausible ceiling (status=0x{status:X8} returnLength={returnLength})"
            : $"[disk] offset validation failed: status=0x{status:X8} returnLength={returnLength} expected>={MinReturnLength}");
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        if (_buffer != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_buffer);
            _buffer = IntPtr.Zero;
        }
    }
}
