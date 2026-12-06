namespace TaskMgrLite.Core;

/// <summary>
/// SystemDiskReader 的偏移/速率哨兵。SystemPerformanceInformation 是未文档化
/// 结构，这里只覆盖纯校验逻辑（长度下限、速率值域），不触发真实的
/// NtQuerySystemInformation——那部分由 --diag-perf 的真机冒烟检查覆盖。
/// </summary>
public static partial class SelfTest
{
    private static void DiskReaderRejectsShortReturnLength()
    {
        True(!SystemDiskReader.HasSufficientLength(SystemDiskReader.MinReturnLength - 1),
            "差一个字节也要拒绝");
        True(SystemDiskReader.HasSufficientLength(SystemDiskReader.MinReturnLength),
            "刚好够长度时接受");
        True(SystemDiskReader.HasSufficientLength(SystemDiskReader.MinReturnLength + 100),
            "更长的缓冲区同样接受");
    }

    private static void DiskReaderRejectsImplausibleRate()
    {
        True(SystemDiskReader.IsPlausibleRate(0), "零速率有效");
        True(SystemDiskReader.IsPlausibleRate(SystemDiskReader.MaxPlausibleBytesPerSec),
            "刚好在上限也接受");
        True(!SystemDiskReader.IsPlausibleRate(SystemDiskReader.MaxPlausibleBytesPerSec + 1),
            "超过上限必须拒绝——偏移错位的典型表现");
        True(!SystemDiskReader.IsPlausibleRate(-1),
            "负速率视为无效（偏移错位的另一种表现，不应该发生在合法计数器上）");
    }
}
