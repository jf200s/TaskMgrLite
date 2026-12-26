using System.Diagnostics;

namespace TaskMgrLite.Core;

/// <summary>
/// --stats 的定时采样与日志：专用工作集、工作集、私有提交、GC、句柄、分配速率。
///
/// 从 MainViewModel 抽出来，是因为它只读“可见行数 / 总数 / 折叠数”这几个计数，
/// 不参与采集和可见序列。真实的自身样本仍由快照应用时通过 <see cref="SetSelfSample"/> 喂进来；
/// 假数据模式没有真实快照，才退回到自己枚举一次。
/// </summary>
public sealed class ProcessStatsReporter : IDisposable
{
    private const double BytesToMb = 1024.0 * 1024.0;

    private readonly uint _selfPid;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private ProcessEnumerator? _enumerator;
    private ProcessSample? _selfSample;
    private long _lastAllocatedBytes = -1;

    public ProcessStatsReporter(uint selfPid) => _selfPid = selfPid;

    /// <summary>真实快照里匹配到自身进程时更新；专用工作集从快照取，保证和“内存”列同源。</summary>
    public void SetSelfSample(in ProcessSample sample) => _selfSample = sample;

    public void Tick(bool useRealData, int visibleRows, int totalRows, int collapsedRows)
    {
        if (!useRealData)
            RefreshSelfSampleFallback();

        SelfMetrics m = SelfMetricsReader.Capture(_selfSample);
        double seconds = _clock.Elapsed.TotalSeconds;

        double allocRate = 0;
        if (_lastAllocatedBytes >= 0)
            allocRate = (m.TotalAllocatedBytes - _lastAllocatedBytes) / BytesToMb / 2.0;
        _lastAllocatedBytes = m.TotalAllocatedBytes;

        Log.WriteLine(
            $"[stats] t={seconds:F0}s " +
            $"专用工作集={m.PrivateWorkingSetMb:F1}MB " +
            $"工作集={m.WorkingSetMb:F1}MB " +
            $"私有提交={m.PrivateCommitMb:F1}MB " +
            $"Gen0={m.Gen0} Gen1={m.Gen1} Gen2={m.Gen2} " +
            $"句柄={m.HandleCount} " +
            $"托管堆={m.ManagedHeapMb:F1}MB " +
            $"分配={allocRate:F2}MB/s " +
            $"可见={visibleRows} 全量={totalRows} 折叠={collapsedRows}");
    }

    private void RefreshSelfSampleFallback()
    {
        _enumerator ??= new ProcessEnumerator();
        if (!_enumerator.SampleRaw(out RawProcessEntry[] raw, out int count, out _))
            return;

        for (int i = 0; i < count; i++)
        {
            if (raw[i].Pid != _selfPid) continue;

            RawProcessEntry e = raw[i];
            _selfSample = new ProcessSample(
                e.Pid, e.ParentPid, e.CreateTime, e.UserTime, e.KernelTime,
                e.WorkingSetPrivate, e.WorkingSet, e.HandleCount, e.ThreadCount,
                CpuPercent: -1, Name: string.Empty);
            return;
        }
    }

    /// <summary>首帧快照后用系统进程数做一次交叉验证日志，仅 --stats 模式调用。</summary>
    public void LogFirstSnapshotCrossCheck(int rowCount)
    {
        try
        {
            Process[] procs = Process.GetProcesses();
            int managed = procs.Length;
            foreach (Process p in procs) p.Dispose();
            Log.WriteLine($"[real] first-snapshot rows={rowCount} managed={managed}");
        }
        catch { /* 交叉验证失败不影响主流程 */ }
    }

    public void Dispose() => _enumerator?.Dispose();
}
