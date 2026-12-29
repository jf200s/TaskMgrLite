namespace TaskMgrLite.Core;

/// <summary>
/// 端口轮询的一帧不可变快照。
///
/// 生产者在独立后台线程构造，数组只读；消费者（NetworkViewModel）在 UI 线程
/// 按 Sequence 丢弃过期帧。与进程快照不同，端口快照不借用池化缓冲，
/// 因为端口视图关闭后整帧可以被 GC 直接回收。
///
/// ProcessNames 同样在后台线程构造（<see cref="PortOwnerIdentity.ResolveCurrent"/>
/// 核验过创建时间的 owner 名字），UI 线程只读取，不再自己做身份解析。
/// </summary>
public sealed class PortSnapshot
{
    public PortSnapshot(
        PortEntry[] entries,
        IReadOnlyDictionary<uint, string> processNames,
        PortQueryStatus status,
        long sequence,
        long timestampUtcTicks)
    {
        Entries = entries;
        ProcessNames = processNames;
        Status = status;
        Sequence = sequence;
        TimestampUtcTicks = timestampUtcTicks;
    }

    /// <summary>只读使用。生产后不再修改。</summary>
    public PortEntry[] Entries { get; }

    /// <summary>owner PID → 已核验的显示名。只读使用，生产后不再修改。</summary>
    public IReadOnlyDictionary<uint, string> ProcessNames { get; }

    public int Count => Entries.Length;
    public PortQueryStatus Status { get; }
    public long Sequence { get; }
    public long TimestampUtcTicks { get; }
}

