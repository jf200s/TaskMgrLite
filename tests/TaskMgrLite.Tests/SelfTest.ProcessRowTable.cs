using TaskMgrLite.ViewModels;

namespace TaskMgrLite.Core;

/// <summary>
/// 数据层（ProcessRowTable）的用例：快照应用、行复用、PID 复用、假数据装载、名称映射。
/// </summary>
public static partial class SelfTest
{
    private static void RowTableAppliesSnapshot()
    {
        var table = new ProcessRowTable();
        var buffer = new[]
        {
            SampleForTable(2, 1, 100, "child.exe", cpu: 5.5, handles: 42),
            SampleForTable(1, 0, 10, "root.exe")
        };

        // BeginSnapshot 只重建节点表；行由 UpdateRows 创建，所以这时还没有行。
        table.BeginSnapshot(buffer, buffer.Length);
        Equal(2, table.NodeCount, "node count");
        Equal(0, table.Count, "rows created only by UpdateRows");

        ProcessSample? self = table.UpdateRows(buffer, buffer.Length, selfPid: 2);
        Equal(2, table.Count, "rows created");
        True(self is { Pid: 2 }, "self sample returned");

        True(table.TryGet(new ProcKey(2, 100), out ProcessRowViewModel child), "child row");
        Equal(42, (int)child.HandleCount, "handle count copied");
        True(child.CpuPercent == 5.5, "cpu copied");
        True(child.MemoryMb == 2.0, "private working set converted to MB");
        EqualText("child.exe", table.OrderValues[0].Name, "order values aligned by index");

        True(table.TryGet(new ProcKey(1, 10), out ProcessRowViewModel rootBefore), "root before");

        var next = new[]
        {
            SampleForTable(1, 0, 10, "root.exe", cpu: 9.0),
            SampleForTable(3, 1, 30, "new.exe")
        };

        table.BeginSnapshot(next, next.Length);
        True(table.IsAlive(new ProcKey(1, 10)), "root alive");
        True(!table.IsAlive(new ProcKey(2, 100)), "child dead");

        var removed = new List<ProcessRowViewModel>();
        table.RemoveDead(removed);
        Equal(1, removed.Count, "dead row removed");
        True(!table.Contains(new ProcKey(2, 100)), "dead key gone");

        table.UpdateRows(next, next.Length, selfPid: 0);
        Equal(2, table.Count, "new row added");
        True(table.TryGet(new ProcKey(1, 10), out ProcessRowViewModel root), "root kept");
        True(ReferenceEquals(rootBefore, root), "existing row reused, not recreated");
        True(root.CpuPercent == 9.0, "existing row updated in place");
    }

    private static void RowTableTreatsPidReuseAsNewRow()
    {
        var table = new ProcessRowTable();
        var first = new[] { SampleForTable(5, 0, 100, "old.exe") };
        table.BeginSnapshot(first, first.Length);
        table.UpdateRows(first, first.Length, selfPid: 0);
        True(table.TryGet(new ProcKey(5, 100), out ProcessRowViewModel oldRow), "old row exists");

        // 同 PID、不同创建时间：旧 key 必须当已退出处理，不能把新进程的数据写进旧行。
        var second = new[] { SampleForTable(5, 0, 200, "new.exe") };
        table.BeginSnapshot(second, second.Length);

        var removed = new List<ProcessRowViewModel>();
        table.RemoveDead(removed);
        Equal(1, removed.Count, "reused pid row removed");
        True(ReferenceEquals(oldRow, removed[0]), "old row instance removed");
        True(!table.Contains(new ProcKey(5, 100)), "old key gone");

        table.UpdateRows(second, second.Length, selfPid: 0);
        True(table.TryGet(new ProcKey(5, 200), out ProcessRowViewModel newRow), "new row exists");
        True(!ReferenceEquals(oldRow, newRow), "new row is a new instance");
        EqualText("new.exe", newRow.Name, "new row name");
    }

    private static void RowTableLoadsItemsAndMapsPids()
    {
        var table = new ProcessRowTable();
        var row = new ProcessRowViewModel(7, 3, "fake.exe", 0, 70);

        table.Load(new[]
        {
            (row, new NodeRef(new ProcKey(7, 70), 3), new NodeOrderValues("fake.exe", 1.5, 2.5, 9))
        });

        Equal(1, table.Count, "loaded row count");
        Equal(1, table.NodeCount, "loaded node count");
        True(table.TryGet(new ProcKey(7, 70), out ProcessRowViewModel loaded), "loaded row lookup");
        True(ReferenceEquals(row, loaded), "loaded row instance kept");
        Equal(3, (int)table.Nodes[0].ParentPid, "loaded parent pid");
    }

    private static void RowTableSyncsDescriptionsOnlyWhenNeeded()
    {
        var table = new ProcessRowTable();
        var buffer = new[] { SampleForTable(1, 0, 10, "root.exe") };
        table.BeginSnapshot(buffer, buffer.Length);

        // 平铺与无搜索帧不读描述表：needed=false 不能碰已对齐数组，整轮 LRU 查找被跳过。
        table.Descriptions[0] = "sentinel";
        table.SyncDescriptions(source: null, needed: false);
        EqualText("sentinel", table.Descriptions[0] ?? string.Empty, "unneeded sync leaves array untouched");

        // 树形搜索帧必须把描述缓存同步进来；source 为 null 时清空旧值。
        table.SyncDescriptions(source: null, needed: true);
        True(table.Descriptions[0] is null, "needed sync clears stale description");
    }

    private static ProcessSample SampleForTable(
        uint pid,
        uint parentPid,
        long createTime,
        string name,
        double cpu = 1.0,
        uint handles = 10)
        => new(
            pid,
            parentPid,
            createTime,
            UserTime: 0,
            KernelTime: 0,
            WorkingSetPrivate: 2 * 1024 * 1024,
            WorkingSet: 3 * 1024 * 1024,
            HandleCount: handles,
            ThreadCount: 1,
            CpuPercent: cpu,
            Name: name);
}
