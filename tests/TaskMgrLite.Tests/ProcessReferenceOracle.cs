using System.Runtime.InteropServices;
using TaskMgrLite.Interop;

namespace TaskMgrLite.Core;

internal readonly record struct OracleReferenceEntry(
    uint ParentPid,
    string Name,
    long CreateTime,
    bool HasCreateTime);

internal readonly record struct OracleParsedEntry(
    uint ParentPid,
    string Name,
    long CreateTime);

internal sealed record OracleReport(
    int ReferenceCount,
    int ParserCount,
    int CommonCount,
    int PpidMismatches,
    int NameMismatches,
    int StartTimeMismatches,
    int OnlyInParser,
    int OnlyInReference,
    string FirstMismatch)
{
    public bool Passed =>
        PpidMismatches == 0 &&
        NameMismatches == 0 &&
        StartTimeMismatches == 0 &&
        OnlyInParser <= 2 &&
        OnlyInReference <= 2;

    public string Summary =>
        $"ref={ReferenceCount} parser={ParserCount} common={CommonCount} " +
        $"ppidBad={PpidMismatches} nameBad={NameMismatches} startBad={StartTimeMismatches} " +
        $"onlyParser={OnlyInParser} onlyRef={OnlyInReference} first={FirstMismatch}";
}

/// <summary>
/// 用与 class 5 无关的公开 ABI 校验 SPI 解析：Toolhelp 快照提供 PID/PPID/exe 名，
/// OpenProcess + GetProcessTimes 提供真实创建时间。只在自检中调用，不进入发布包。
/// </summary>
internal static class ProcessReferenceOracle
{
    private const uint Th32csSnapprocess = 0x0000_0002;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public uint Size;
        public uint CntUsage;
        public uint ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId;
        public uint CntThreads;
        public uint ParentProcessId;
        public int PriClassBase;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref ProcessEntry32 lppe);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref ProcessEntry32 lppe);

    public static string VerifyLive()
    {
        string lastSummary = "not run";
        uint selfPid = (uint)Environment.ProcessId;

        // 两次快照之间允许少量进程生灭；若恰好有 >2 个瞬态差异，短暂退避后重试。
        for (int attempt = 0; attempt < 4; attempt++)
        {
            Dictionary<uint, OracleReferenceEntry> reference = CaptureReference();
            Dictionary<uint, OracleParsedEntry> parser = CaptureParser();
            OracleReport report = Compare(reference, parser);
            lastSummary = report.Summary;

            if (report.Passed)
            {
                bool selfOk =
                    reference.TryGetValue(selfPid, out OracleReferenceEntry refSelf) &&
                    parser.TryGetValue(selfPid, out OracleParsedEntry parsedSelf) &&
                    refSelf.HasCreateTime &&
                    refSelf.CreateTime != 0 &&
                    refSelf.CreateTime == parsedSelf.CreateTime;

                if (selfOk)
                    return report.Summary;

                lastSummary += " self process missing or CreateTime mismatch";
            }

            if (attempt < 3)
                Thread.Sleep(60);
        }

        throw new Exception("SPI vs Toolhelp oracle failed: " + lastSummary);
    }

    public static OracleReport Compare(
        IReadOnlyDictionary<uint, OracleReferenceEntry> reference,
        IReadOnlyDictionary<uint, OracleParsedEntry> parser)
    {
        int common = 0, ppidBad = 0, nameBad = 0, startBad = 0;
        string firstMismatch = string.Empty;

        foreach ((uint pid, OracleReferenceEntry refEntry) in reference)
        {
            if (!parser.TryGetValue(pid, out OracleParsedEntry parsed))
                continue;

            common++;

            if (refEntry.ParentPid != parsed.ParentPid)
            {
                ppidBad++;
                RecordFirst(ref firstMismatch, $"pid {pid} PPID {parsed.ParentPid}!={refEntry.ParentPid}");
            }

            // PID 0 在 Toolhelp 与 SPI 中的显示名标签可能不同，名字只对非 Idle 比较。
            if (pid != 0 && !string.Equals(refEntry.Name, parsed.Name, StringComparison.OrdinalIgnoreCase))
            {
                nameBad++;
                RecordFirst(ref firstMismatch, $"pid {pid} Name [{parsed.Name}]!=[{refEntry.Name}]");
            }

            if (refEntry.HasCreateTime)
            {
                if (refEntry.CreateTime != parsed.CreateTime)
                {
                    startBad++;
                    RecordFirst(ref firstMismatch, $"pid {pid} CreateTime {parsed.CreateTime}!={refEntry.CreateTime}");
                }
            }
        }

        int onlyParser = 0, onlyRef = 0;
        foreach (uint pid in parser.Keys)
        {
            if (!reference.ContainsKey(pid))
                onlyParser++;
        }

        foreach (uint pid in reference.Keys)
        {
            if (!parser.ContainsKey(pid))
                onlyRef++;
        }

        return new OracleReport(
            reference.Count, parser.Count, common,
            ppidBad, nameBad, startBad, onlyParser, onlyRef, firstMismatch);
    }

    private static void RecordFirst(ref string firstMismatch, string detail)
    {
        if (firstMismatch.Length == 0)
            firstMismatch = detail;
    }

    private static Dictionary<uint, OracleReferenceEntry> CaptureReference()
    {
        var result = new Dictionary<uint, OracleReferenceEntry>();
        IntPtr snapshot = CreateToolhelp32Snapshot(Th32csSnapprocess, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
            throw new InvalidOperationException($"CreateToolhelp32Snapshot failed win32={Marshal.GetLastWin32Error()}");

        try
        {
            var entry = new ProcessEntry32
            {
                Size = (uint)Marshal.SizeOf<ProcessEntry32>(),
                ExeFile = string.Empty
            };

            if (!Process32FirstW(snapshot, ref entry))
                throw new InvalidOperationException($"Process32FirstW failed win32={Marshal.GetLastWin32Error()}");

            do
            {
                uint pid = entry.ProcessId;
                bool hasCreateTime = ProcessIdentity.TryGetLiveCreateTime(pid, out long createTime);
                result[pid] = new OracleReferenceEntry(
                    entry.ParentProcessId,
                    entry.ExeFile ?? string.Empty,
                    createTime,
                    hasCreateTime);
            }
            while (Process32NextW(snapshot, ref entry));

            return result;
        }
        finally
        {
            NativeMethods.CloseHandle(snapshot);
        }
    }

    private static Dictionary<uint, OracleParsedEntry> CaptureParser()
    {
        using var enumerator = new ProcessEnumerator();
        if (!enumerator.SampleRaw(out RawProcessEntry[] raw, out int count, out uint status))
            throw new InvalidOperationException($"ProcessEnumerator.SampleRaw failed ntstatus=0x{status:X8}");

        var result = new Dictionary<uint, OracleParsedEntry>(count);
        for (int i = 0; i < count; i++)
        {
            RawProcessEntry item = raw[i];
            string name = item.NameByteLength > 0
                ? Marshal.PtrToStringUni(item.NamePointer, item.NameByteLength / 2) ?? string.Empty
                : string.Empty;
            result[item.Pid] = new OracleParsedEntry(item.ParentPid, name, item.CreateTime);
        }

        return result;
    }
}
