using TaskMgrLite.Core;

namespace TaskMgrLite.ViewModels;

public sealed partial class MainViewModel
{
    /// <summary>提前启动首份数据；Loaded 再调用 Start 时不会重复启动采集器。</summary>
    internal void StartData()
    {
        if (_dataStarted) return;
        _dataStarted = true;

        if (UseRealData)
        {
            StartCollector();
        }
        else
        {
            LoadFakeRows();
            TaskMgrLite.Diagnostics.StartupProbe.MarkDataReady();
            _fake.StartMutating(() => Rows);
        }
    }

    public void Start()
    {
        StartData();

        if (_statsEnabled)
        {
            Log.WriteLine("[stats] 采样开始：专用工作集 / 工作集 / 私有提交 / Gen2 / 句柄 / 分配速率");
            _statsTimer.Start();
        }

        if (_probeExit)
            TaskMgrLite.Diagnostics.StartupProbe.ScheduleExit();
    }

    /// <summary>窗口 Loaded 时直接应用提前采集完成的快照；后续已排队空调用会安全返回。</summary>
    internal void ApplyLatestSnapshot() => PullSnapshot();

    /// <summary>测试用：绕开采集线程直接应用一帧快照。</summary>
    internal void ApplySnapshotForTest(ProcessSample[] buffer, int count) =>
        ApplySnapshot(new ProcessSnapshot(buffer, count, 0, 0, returner: null));
}
