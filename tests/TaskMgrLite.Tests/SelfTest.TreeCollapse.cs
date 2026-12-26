using TaskMgrLite.ViewModels;

namespace TaskMgrLite.Core;

/// <summary>
/// 折叠状态：折叠后子树的可见性、子进程出生/退出、剪枝与显式展开。
/// 与 SelfTest.Tree.cs 同属 partial SelfTest，私有的断言与建树辅助方法跨文件可见。
/// </summary>
public static partial class SelfTest
{
    private static void CollapseHidesSubtree()
    {
        NodeRef[] nodes = Nodes((1, 0), (2, 1), (3, 1), (4, 2));
        List<FlatNode> flat = Flatten(nodes, new ProcKey(2, 1));

        // 折叠 2 时 2 自己仍然可见，隐藏的是子节点 4
        ExpectPids(new uint[] { 1, 2, 3 }, flat, "collapse 2");
    }

    private static void CollapseKeepsNode()
    {
        NodeRef[] nodes = Nodes((1, 0), (2, 1), (3, 1));
        List<FlatNode> flat = Flatten(nodes, new ProcKey(1, 1));

        ExpectPids(new uint[] { 1 }, flat, "collapse root");
    }

    private static void ChildBornWhileCollapsed()
    {
        // 父 2 被折叠，此时 5 才启动
        NodeRef[] nodes = Nodes((1, 0), (2, 1), (3, 1), (5, 2));
        List<FlatNode> flat = Flatten(nodes, new ProcKey(2, 1));

        ExpectPids(new uint[] { 1, 2, 3 }, flat, "new child stays hidden");
    }

    private static void ChildBornWhileCollapsedThenExpand()
    {
        ProcKey parent = new(2, 1);
        NodeRef[] nodes = Nodes((1, 0), (2, 1), (3, 1), (5, 2));

        var collapsed = new HashSet<ProcKey> { parent };
        var parents = new HashSet<ProcKey>();
        List<FlatNode> flat = Flatten(nodes, collapsed, parents);

        ExpectPids(new uint[] { 1, 2, 3 }, flat, "collapsed before expand");
        True(parents.Contains(parent), "parent with new child is tracked");

        collapsed.Remove(parent);
        flat = Flatten(nodes, collapsed, parents);

        ExpectPids(new uint[] { 1, 2, 5, 3 }, flat, "after expand");
        ExpectDepths(new int[] { 0, 1, 2, 1 }, flat, "after expand depths");
    }

    private static void ChildDiesWhileCollapsed()
    {
        NodeRef[] before = Nodes((1, 0), (2, 1), (3, 1), (4, 2));
        NodeRef[] after = Nodes((1, 0), (2, 1), (3, 1));   // 4 退出

        ExpectPids(new uint[] { 1, 2, 3 }, Flatten(before, new ProcKey(2, 1)), "before");
        ExpectPids(new uint[] { 1, 2, 3 }, Flatten(after, new ProcKey(2, 1)), "after");
    }

    private static void CollapsePrunedOnDeath()
    {
        var collapsed = new HashSet<ProcKey> { new(1, 1), new(2, 1), new(3, 1) };
        var alive = new HashSet<ProcKey> { new(1, 1), new(3, 1) };

        CollapseState.Prune(collapsed, k => !alive.Contains(k));

        Equal(2, collapsed.Count, "pruned count");
        True(!collapsed.Contains(new ProcKey(2, 1)), "dead key removed");
        True(collapsed.Contains(new ProcKey(3, 1)), "alive key kept");
    }

    private static void LastChildDeathReleasesCollapse()
    {
        ProcKey parent = new(1, 1);
        var collapsed = new HashSet<ProcKey> { parent };
        var parents = new HashSet<ProcKey>();

        // 有子进程时，折叠有效
        Flatten(Nodes((1, 0), (2, 1)), collapsed, parents);
        Equal(1, collapsed.Count, "collapse stays while a child exists");
        True(parents.Contains(parent), "parent tracked while child exists");

        // 最后一个子进程退出：展平后 parents 为空，折叠状态应被释放
        Flatten(Nodes((1, 0)), collapsed, parents);
        int removed = CollapseState.Prune(collapsed, k => !parents.Contains(k));
        Equal(1, removed, "leaf collapse removed");
        Equal(0, collapsed.Count, "collapse released");

        // 未来再有子进程出生时，父进程按默认展开处理
        List<FlatNode> flat = Flatten(Nodes((1, 0), (3, 1)), collapsed, parents);
        ExpectPids(new uint[] { 1, 3 }, flat, "new child visible after release");
        ExpectDepths(new int[] { 0, 1 }, flat, "new child depth");
    }

    private static void ParentDiesWhileCollapsed()
    {
        ProcKey deadParent = new(1, 1);
        var collapsed = new HashSet<ProcKey> { deadParent };
        var parents = new HashSet<ProcKey>();

        // 父 1 退出，子 2 升为根；3 是 2 的子进程
        List<FlatNode> flat = Flatten(Nodes((2, 1), (3, 2)), collapsed, parents);

        ExpectPids(new uint[] { 2, 3 }, flat, "orphan promoted");
        ExpectDepths(new int[] { 0, 1 }, flat, "orphan depth");

        int removed = CollapseState.Prune(collapsed, k => !parents.Contains(k));
        Equal(1, removed, "dead parent collapse removed");
        Equal(0, collapsed.Count, "dead parent collapse gone");
    }

    private static void ToggleRejectsStaleOrLeaf()
    {
        ProcKey parent = new(1, 1);
        ProcKey leaf = new(2, 1);
        ProcKey dead = new(3, 1);

        var collapsed = new HashSet<ProcKey>();
        var parents = new HashSet<ProcKey> { parent };

        True(CollapseState.Toggle(collapsed, parent, parents), "toggle on");
        True(collapsed.Contains(parent), "parent collapsed");

        True(CollapseState.Toggle(collapsed, parent, parents), "toggle off");
        True(!collapsed.Contains(parent), "parent expanded");

        True(!CollapseState.Toggle(collapsed, leaf, parents), "leaf rejected");
        True(!CollapseState.Toggle(collapsed, dead, parents), "dead key rejected");
        Equal(0, collapsed.Count, "invalid toggles leave set empty");
    }

    private static void CollapseSetExplicit()
    {
        ProcKey parent = new(1, 1);
        var collapsed = new HashSet<ProcKey>();
        var parents = new HashSet<ProcKey> { parent };

        True(CollapseState.Set(collapsed, parent, expand: false, parents), "collapse changes");
        True(collapsed.Contains(parent), "parent collapsed");

        True(!CollapseState.Set(collapsed, parent, expand: false, parents), "repeat collapse no-op");

        True(CollapseState.Set(collapsed, parent, expand: true, parents), "expand changes");
        True(!collapsed.Contains(parent), "parent expanded");

        True(!CollapseState.Set(collapsed, parent, expand: true, parents), "repeat expand no-op");
    }

    private static void LeafExplicitExpandRejected()
    {
        ProcKey parent = new(1, 1);
        ProcKey leaf = new(2, 1);
        var collapsed = new HashSet<ProcKey>();
        var parents = new HashSet<ProcKey> { parent };

        True(!CollapseState.Set(collapsed, leaf, expand: false, parents), "leaf collapse rejected");
        True(!CollapseState.Set(collapsed, leaf, expand: true, parents), "leaf expand rejected");
        Equal(0, collapsed.Count, "leaf leaves set empty");
    }

    private static void CollapseBoundedUnderChurn()
    {
        var collapsed = new HashSet<ProcKey>();
        var alive = new HashSet<ProcKey>();

        for (uint i = 1; i <= 500; i++)
        {
            alive.Add(new ProcKey(i, 1));
            if (i % 3 == 0) collapsed.Add(new ProcKey(i, 1));
        }

        var dead = new List<ProcKey>();
        var isDead = new Predicate<ProcKey>(k => !alive.Contains(k));

        for (uint tick = 0; tick < 500; tick++)
        {
            dead.Clear();
            foreach (ProcKey k in alive)
                if (k.Pid <= tick * 2) dead.Add(k);

            foreach (ProcKey k in dead) alive.Remove(k);

            for (uint i = 0; i < 10; i++)
            {
                uint pid = 10_000 + tick * 10 + i;
                alive.Add(new ProcKey(pid, 1));
                if (pid % 3 == 0) collapsed.Add(new ProcKey(pid, 1));
            }

            CollapseState.Prune(collapsed, isDead);
            True(collapsed.Count <= alive.Count, $"collapsed <= alive at tick {tick}");
        }
    }

    private static void ViewModelToggleExpandedCollapsesAndExpands()
    {
        var vm = new MainViewModel(useRealData: false, stats: false, probeExit: false);
        try
        {
            vm.RequestRefresh();

            ProcessRowViewModel? parent = null;
            foreach (ProcessRowViewModel r in vm.Rows)
            {
                if (r.HasChildren && r.IsExpanded)
                {
                    parent = r;
                    break;
                }
            }
            True(parent is not null, "fake data has an expanded parent with children");
            if (parent is null) return;

            int expandedRows = vm.Rows.Count;
            vm.ToggleExpanded(parent);
            True(!parent.IsExpanded, "toggle collapses expanded row");
            True(vm.Rows.Count < expandedRows, "collapse removes visible rows");
            foreach (ProcessRowViewModel r in vm.Rows)
                True(r.ParentPid != parent.Pid, "collapsed parent has no visible direct children");

            vm.ToggleExpanded(parent);
            True(parent.IsExpanded, "second toggle expands collapsed row");
            Equal(expandedRows, vm.Rows.Count, "expand restores visible row count");
        }
        finally
        {
            vm.Dispose();
        }
    }
}
