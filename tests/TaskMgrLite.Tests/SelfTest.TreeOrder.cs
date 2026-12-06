using System.ComponentModel;

namespace TaskMgrLite.Core;

/// <summary>
/// 树形的同级排序与搜索过滤（TreeOrderOptions）：只改变同级之间的先后，
/// 前序结构、深度、折叠和杀进程树都不能受影响。
/// </summary>
public static partial class SelfTest
{
    // 测试用森林：PID、父 PID、名称、CPU %、内存 MB、句柄。
    // 输入顺序故意打乱，任何“照搬输入顺序”的实现都会露馅。
    private static readonly (uint Pid, uint Parent, string Name, double Cpu, double Mem, uint Handles)[] Forest =
    {
        (13, 10, "edge",     0.5, 200, 100),
        (40,  0, "dwm",      0.3,  30, 120),
        (20,  0, "explorer", 4.0,  80, 700),
        (11, 10, "chrome",   3.0, 300, 300),
        (31, 30, "node",     2.5, 250, 400),
        (10,  0, "svchost",  1.0, 100, 500),
        (22, 20, "conhost",  0.1,  10,  50),
        (32, 31, "git",      0.0,  20,  80),
        (21, 20, "Code",     1.5, 400, 200),
        (12, 10, "Audiodg",  2.0,  50, 900),
        (30,  0, "Teams",    0.2,  60, 150),
    };

    private static void TreeDefaultOrderIsNameThenPid()
    {
        // 没选排序列：根和同级都按名称排（忽略大小写），不再跟随输入顺序。
        // 这里的名称互不相同，所以只验证名称；同名的决胜在 TieBreak 用例里。
        ExpectTree(
            new uint[] { 40, 20, 21, 22, 10, 12, 11, 13, 30, 31, 32 },
            new int[] { 0, 0, 1, 1, 0, 1, 1, 1, 0, 1, 2 },
            FlattenOrdered(DefaultOrder()));
    }

    private static void TreeDefaultOptionsKeepInputOrder()
    {
        // 不传规则时必须保持旧行为：现有调用点和既有用例都依赖它。
        ExpectTree(
            new uint[] { 40, 20, 22, 21, 10, 13, 11, 12, 30, 31, 32 },
            new int[] { 0, 0, 1, 1, 0, 1, 1, 1, 0, 1, 2 },
            FlattenOrdered(default));
    }

    private static void TreeSiblingSortNumericColumns()
    {
        // 内存降序：根从大到小，每个父进程下的子进程也从大到小；父子仍然相邻。
        ExpectTree(
            new uint[] { 10, 11, 13, 12, 20, 21, 22, 30, 31, 32, 40 },
            new int[] { 0, 1, 1, 1, 0, 1, 1, 0, 1, 2, 0 },
            FlattenOrdered(Sorted("MemoryMb", ListSortDirection.Descending)));

        // 升序是整体翻转，不只是把根翻转。
        ExpectTree(
            new uint[] { 40, 30, 31, 32, 20, 22, 21, 10, 12, 13, 11 },
            new int[] { 0, 0, 1, 2, 0, 1, 1, 0, 1, 1, 1 },
            FlattenOrdered(Sorted("MemoryMb", ListSortDirection.Ascending)));

        ExpectTree(
            new uint[] { 20, 21, 22, 10, 12, 11, 13, 30, 31, 32, 40 },
            new int[] { 0, 1, 1, 0, 1, 1, 1, 0, 1, 2, 0 },
            FlattenOrdered(Sorted("HandleCount", ListSortDirection.Descending)));

        ExpectTree(
            new uint[] { 20, 21, 22, 10, 11, 12, 13, 40, 30, 31, 32 },
            new int[] { 0, 1, 1, 0, 1, 1, 1, 0, 0, 1, 2 },
            FlattenOrdered(Sorted("CpuPercent", ListSortDirection.Descending)));
    }

    private static void TreeSiblingSortTextAndPid()
    {
        ExpectTree(
            new uint[] { 30, 31, 32, 10, 13, 11, 12, 20, 22, 21, 40 },
            new int[] { 0, 1, 2, 0, 1, 1, 1, 0, 1, 1, 0 },
            FlattenOrdered(Sorted("Name", ListSortDirection.Descending)));

        ExpectTree(
            new uint[] { 10, 11, 12, 13, 20, 21, 22, 30, 31, 32, 40 },
            new int[] { 0, 1, 1, 1, 0, 1, 1, 0, 1, 2, 0 },
            FlattenOrdered(Sorted("Pid", ListSortDirection.Ascending)));

        ExpectTree(
            new uint[] { 40, 30, 31, 32, 20, 22, 21, 10, 13, 12, 11 },
            new int[] { 0, 0, 1, 2, 0, 1, 1, 0, 1, 1, 1 },
            FlattenOrdered(Sorted("Pid", ListSortDirection.Descending)));
    }

    private static void TreeSiblingSortTieBreaksByPid()
    {
        // 两个根同名同内存，三个子进程内存相同：决胜顺序始终是 PID 升序，与方向无关。
        var nodes = Nodes((50, 0), (13, 10), (10, 0), (12, 10), (11, 10));
        var values = new[]
        {
            new NodeOrderValues("svchost", 1, 100, 1),
            new NodeOrderValues("x", 1, 100, 1),
            new NodeOrderValues("svchost", 1, 100, 1),
            new NodeOrderValues("x", 1, 100, 1),
            new NodeOrderValues("x", 1, 100, 1),
        };

        foreach (ListSortDirection direction in new[] { ListSortDirection.Ascending, ListSortDirection.Descending })
        {
            var output = new List<FlatNode>();
            new TreeFlattener().Flatten(
                nodes, nodes.Length, new HashSet<ProcKey>(), output, null,
                new TreeOrderOptions(new SortState("MemoryMb", direction), values, null));

            ExpectPids(new uint[] { 10, 11, 12, 13, 50 }, output, $"memory {direction}");
        }

        // 不可排序的列（命令行）退化成默认的名称顺序，而不是抛异常。
        var fallback = new List<FlatNode>();
        new TreeFlattener().Flatten(
            nodes, nodes.Length, new HashSet<ProcKey>(), fallback, null,
            new TreeOrderOptions(new SortState("CommandLine", ListSortDirection.Descending), values, null));
        ExpectPids(new uint[] { 10, 11, 12, 13, 50 }, fallback, "unsortable key falls back to name order");
    }

    private static void TreeSiblingSortIsInputOrderIndependent()
    {
        // 同一片森林倒着喂进去，结果必须一模一样：顺序不再取决于系统枚举顺序。
        uint[] expected = { 10, 11, 13, 12, 20, 21, 22, 30, 31, 32, 40 };

        var nodes = new NodeRef[Forest.Length];
        var values = new NodeOrderValues[Forest.Length];

        for (int i = 0; i < Forest.Length; i++)
        {
            (uint pid, uint parent, string name, double cpu, double mem, uint handles) = Forest[Forest.Length - 1 - i];
            nodes[i] = new NodeRef(new ProcKey(pid, 1), parent);
            values[i] = new NodeOrderValues(name, cpu, mem, handles);
        }

        var output = new List<FlatNode>();
        new TreeFlattener().Flatten(
            nodes, nodes.Length, new HashSet<ProcKey>(), output, null,
            new TreeOrderOptions(new SortState("MemoryMb", ListSortDirection.Descending), values, null));

        ExpectPids(expected, output, "reversed input");
    }

    private static void TreeFilterRebuildsForest()
    {
        var parents = new HashSet<ProcKey>();

        // 名称含 o 的行：10 11 12 20 21 22 31。13、32 不匹配；30 自己不匹配，
        // 所以 31 不该挂在看不见的 30 下面，而是升为根、深度 0。
        List<FlatNode> flat = FlattenOrdered(new TreeOrderOptions(SortState.Empty, ForestValues(), "o"), parents: parents);

        ExpectTree(
            new uint[] { 20, 21, 22, 31, 10, 12, 11 },
            new int[] { 0, 1, 1, 0, 0, 1, 1 },
            flat);

        // 31 的子进程 32 被过滤掉，界面上不该有展开箭头；10 的子进程还在，箭头保留。
        EqualText("+---+--", Flags(flat), "expander follows the filtered tree");
        EqualText("10,20", ParentPids(parents), "only visible parents are collapsible");
    }

    private static void TreeFilterMatchesPid()
    {
        // 搜索词也按 PID 子串匹配：13 30 31 32。13 的父进程 10 不匹配，升为根。
        List<FlatNode> flat = FlattenOrdered(new TreeOrderOptions(SortState.Empty, ForestValues(), "3"));

        ExpectTree(new uint[] { 13, 30, 31, 32 }, new int[] { 0, 0, 1, 2 }, flat);
        EqualText("-++-", Flags(flat), "expander flags for pid filter");
    }

    private static void TreeFilterCombinesWithSortAndCollapse()
    {
        // 过滤 + 排序：根按内存降序是 31(250) 10(100) 20(80)，子进程同样重排。
        List<FlatNode> sorted = FlattenOrdered(
            new TreeOrderOptions(new SortState("MemoryMb", ListSortDirection.Descending), ForestValues(), "o"));
        ExpectTree(new uint[] { 31, 10, 11, 12, 20, 21, 22 }, new int[] { 0, 0, 1, 1, 0, 1, 1 }, sorted);

        // 过滤 + 折叠：折叠过的父进程仍然是折叠状态，自己可见、子进程隐藏。
        var collapsed = new HashSet<ProcKey> { new(10, 1) };
        var parents = new HashSet<ProcKey>();
        List<FlatNode> folded = FlattenOrdered(
            new TreeOrderOptions(SortState.Empty, ForestValues(), "o"), collapsed, parents);
        ExpectTree(new uint[] { 20, 21, 22, 31, 10 }, new int[] { 0, 1, 1, 0, 0 }, folded);
        EqualText("+---+", Flags(folded), "collapsed parent keeps its expander");
        EqualText("10,20", ParentPids(parents), "collapse set still valid under filter");
    }

    private static void TreeFilterNoMatchAndBlank()
    {
        var parents = new HashSet<ProcKey>();

        // 一条都不匹配：空列表，没有可折叠的父节点。
        List<FlatNode> none = FlattenOrdered(new TreeOrderOptions(SortState.Empty, ForestValues(), "zzz"), parents: parents);
        Equal(0, none.Count, "no match is empty");
        Equal(0, parents.Count, "no match has no parents");

        // 全是空白的搜索词等于不过滤。
        Equal(Forest.Length, FlattenOrdered(new TreeOrderOptions(SortState.Empty, ForestValues(), "   ")).Count, "blank filter keeps all rows");
    }

    private static void TreeFilterSkipsCycleFallback()
    {
        // 1 和 2 互为父节点：只能靠成环兜底发出来。
        NodeRef[] nodes = Nodes((1, 2), (2, 1));
        var values = new[]
        {
            new NodeOrderValues("b", 0, 0, 0),
            new NodeOrderValues("a", 0, 0, 0),
        };
        var collapsed = new HashSet<ProcKey>();

        var both = new List<FlatNode>();
        new TreeFlattener().Flatten(nodes, 2, collapsed, both);
        ExpectPids(new uint[] { 1, 2 }, both, "cycle fallback emits both");

        // 过滤后只剩一个：它成了根，兜底循环不能把被过滤掉的那个再补发出来。
        var only = new List<FlatNode>();
        new TreeFlattener().Flatten(
            nodes, 2, collapsed, only, null, new TreeOrderOptions(SortState.Empty, values, "b"));
        ExpectPids(new uint[] { 1 }, only, "cycle fallback skips filtered node");
        Equal(0, only[0].Depth, "sole survivor is a root");
    }

    private static void TreeFilterDoesNotLeakIntoKillPlan()
    {
        NodeRef[] nodes = ForestNodes();
        var flattener = new TreeFlattener();
        var collapsed = new HashSet<ProcKey>();
        var output = new List<FlatNode>();

        flattener.Flatten(
            nodes, nodes.Length, collapsed, output, null,
            new TreeOrderOptions(SortState.Empty, ForestValues(), "o"));
        Equal(7, output.Count, "filtered flatten ran");

        // 过滤状态下 30/31/32 一行都不可见，但“结束进程树”必须仍按完整结构生成计划。
        var plan = new List<ProcKey>();
        True(flattener.TryCollectSubtreePostOrder(nodes, nodes.Length, new ProcKey(30, 1), plan), "root found after filtered flatten");
        ExpectKeyPids(new uint[] { 32, 31, 30 }, plan, "kill plan ignores the filter");

        // 过滤状态也不能漏到下一次普通展平。
        flattener.Flatten(nodes, nodes.Length, collapsed, output);
        Equal(Forest.Length, output.Count, "plain flatten after a filtered one is complete");
    }

    private static void TreeFilterGrowsPastInitialCapacity()
    {
        const int count = 1100;
        var nodes = new NodeRef[count];
        int expected = 0;

        for (int i = 0; i < count; i++)
        {
            uint pid = (uint)(i + 1);
            nodes[i] = new NodeRef(new ProcKey(pid, 1), 0);
            if (pid.ToString().Contains('1')) expected++;
        }

        // Values 为 null：没有名称可比，只能按 PID 匹配，也不排序。
        var output = new List<FlatNode>();
        new TreeFlattener().Flatten(
            nodes, count, new HashSet<ProcKey>(), output, null,
            new TreeOrderOptions(SortState.Empty, null, "1"));

        Equal(expected, output.Count, "filter past the initial 1024 capacity");
        True(output.All(n => n.Key.Pid.ToString().Contains('1')), "only matching rows are emitted");
    }

    private static void TreeOrderSteadyStateAllocatesNothing()
    {
        const int count = 400;
        var nodes = new NodeRef[count];
        var values = new NodeOrderValues[count];
        var collapsed = new HashSet<ProcKey>();

        for (int i = 0; i < count; i++)
        {
            uint pid = (uint)(i + 1);
            uint parentPid = i == 0 ? 0u : (uint)((i - 1) / 3 + 1);
            var key = new ProcKey(pid, 1000 + i);

            nodes[i] = new NodeRef(key, parentPid);
            values[i] = new NodeOrderValues($"p{i}", i % 7, (i * 37) % 512, (uint)(i % 13));
            if (i % 17 == 0) collapsed.Add(key);
        }

        var flattener = new TreeFlattener();
        var parents = new HashSet<ProcKey>();
        var output = new List<FlatNode>(count);

        // 排序和过滤同时生效；名称都含 "p"，匹配判定每一帧都要做一遍。
        TreeOrderOptions options = new TreeOrderOptions(
            new SortState("MemoryMb", ListSortDirection.Descending), values, "p");

        // 预热：让数组、字典、HashSet 的容量都达到稳态
        for (int i = 0; i < 32; i++)
            flattener.Flatten(nodes, count, collapsed, output, parents, options);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++)
            flattener.Flatten(nodes, count, collapsed, output, parents, options);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        True(allocated == 0, $"sorted steady state allocated {allocated} bytes over 200 flattens");
    }

    private static void SiblingComparerNaNIsConsistent()
    {
        // 0 号和 2 号的 CPU 是 NaN，1 号是 5。
        NodeRef[] nodes = Nodes((1, 0), (2, 0), (3, 0));
        var values = new[]
        {
            new NodeOrderValues("a", double.NaN, 0, 0),
            new NodeOrderValues("b", 5, 0, 0),
            new NodeOrderValues("c", double.NaN, 0, 0),
        };

        var comparer = new SiblingComparer();
        int[] order = { 0, 1, 2 };

        // double.CompareTo 把 NaN 当作最小值：升序排最前、降序排最后，
        // 比较关系保持传递，不会让排序器拿到自相矛盾的输入。
        comparer.Configure(new SortState("CpuPercent", ListSortDirection.Ascending), nodes, values);
        comparer.Sort(order, 0, order.Length);
        EqualText("0,2,1", string.Join(',', order), "NaN sorts first when ascending");

        comparer.Configure(new SortState("CpuPercent", ListSortDirection.Descending), nodes, values);
        comparer.Sort(order, 0, order.Length);
        EqualText("1,0,2", string.Join(',', order), "NaN sorts last when descending");
    }

    private static void TreeSiblingOrderIsStickyBetweenSnapshots()
    {
        // 同一个 TreeFlattener 连续展平，模拟每秒一份快照。
        NodeRef[] nodes = ForestNodes();
        NodeOrderValues[] values = ForestValues();
        var flattener = new TreeFlattener();
        var output = new List<FlatNode>();
        var collapsed = new HashSet<ProcKey>();
        var sort = new SortState("MemoryMb", ListSortDirection.Descending);

        flattener.Flatten(nodes, nodes.Length, collapsed, output, null, new TreeOrderOptions(sort, values, null));
        ExpectPids(new uint[] { 10, 11, 13, 12, 20, 21, 22, 30, 31, 32, 40 }, output, "first flatten sorts by memory desc");

        // 数值变了（12 涨到 999 MB，40 涨到 500 MB），但成员没变：顺序不动，行不来回跳。
        SetMemory(values, 12, 999);
        SetMemory(values, 40, 500);

        flattener.Flatten(nodes, nodes.Length, collapsed, output, null, new TreeOrderOptions(sort, values, null));
        ExpectPids(new uint[] { 10, 11, 13, 12, 20, 21, 22, 30, 31, 32, 40 }, output, "changed values do not reorder");

        // 进程退出（30 带着子树一起走）：剩下的根保持相对顺序。
        bool Gone(uint pid) => pid is 30 or 31 or 32;
        NodeRef[] shrunk = nodes.Where(n => !Gone(n.Key.Pid)).ToArray();
        NodeOrderValues[] shrunkValues = values.Where((v, i) => !Gone(nodes[i].Key.Pid)).ToArray();

        flattener.Flatten(shrunk, shrunk.Length, collapsed, output, null, new TreeOrderOptions(sort, shrunkValues, null));
        ExpectPids(new uint[] { 10, 11, 13, 12, 20, 21, 22, 40 }, output, "exit does not reshuffle");

        // 新进程出生：已有的行不动，新进程按当前数值插进它那一组（15 只有 1 MB，排在最后）；
        // 其它组更不动，40 即使已经 500 MB 仍排在最后。
        NodeRef[] grown = shrunk.Append(new NodeRef(new ProcKey(15, 1), 10)).ToArray();
        NodeOrderValues[] grownValues = shrunkValues.Append(new NodeOrderValues("new", 0, 1, 0)).ToArray();

        flattener.Flatten(grown, grown.Length, collapsed, output, null, new TreeOrderOptions(sort, grownValues, null));
        ExpectPids(new uint[] { 10, 11, 13, 12, 15, 20, 21, 22, 40 }, output, "birth inserts the new row without moving others");

        // 15 之后涨到 800 MB 也不动：它已经不是新成员，排序不是实时的。
        grownValues[^1] = grownValues[^1] with { MemoryMb = 800 };

        flattener.Flatten(grown, grown.Length, collapsed, output, null, new TreeOrderOptions(sort, grownValues, null));
        ExpectPids(new uint[] { 10, 11, 13, 12, 15, 20, 21, 22, 40 }, output, "a row that is no longer new does not move");

        // 再来一个新进程，数值很大：同样只是插进去，落在最前，其它行不动。
        NodeRef[] grown2 = grown.Append(new NodeRef(new ProcKey(16, 1), 10)).ToArray();
        NodeOrderValues[] grownValues2 = grownValues.Append(new NodeOrderValues("big", 0, 9999, 0)).ToArray();

        flattener.Flatten(grown2, grown2.Length, collapsed, output, null, new TreeOrderOptions(sort, grownValues2, null));
        ExpectPids(new uint[] { 10, 16, 11, 13, 12, 15, 20, 21, 22, 40 }, output, "large new row is inserted near the front");

        // 重新点列头（方向翻转）：所有组按当前数值整组重排（此时 15 已是 800 MB）。
        sort = new SortState("MemoryMb", ListSortDirection.Ascending);

        flattener.Flatten(grown2, grown2.Length, collapsed, output, null, new TreeOrderOptions(sort, grownValues2, null));
        ExpectPids(new uint[] { 20, 22, 21, 10, 13, 11, 15, 12, 16, 40 }, output, "sort change re-sorts every group");
    }

    private static void TreeSiblingOrderUnderFilterChange()
    {
        NodeRef[] nodes = ForestNodes();
        NodeOrderValues[] values = ForestValues();
        var flattener = new TreeFlattener();
        var output = new List<FlatNode>();
        var collapsed = new HashSet<ProcKey>();
        var sort = new SortState("MemoryMb", ListSortDirection.Descending);

        flattener.Flatten(nodes, nodes.Length, collapsed, output, null, new TreeOrderOptions(sort, values, null));
        SetMemory(values, 12, 999);

        // 搜索 "o"：7 行匹配。留在同一组里的行保持原顺序（10 的子进程仍是 11 在 12 前）；
        // 31 的父进程 30 不匹配，它升为根，根这一组来了新成员，按内存重排：31(250) 10(100) 20(80)。
        flattener.Flatten(nodes, nodes.Length, collapsed, output, null, new TreeOrderOptions(sort, values, "o"));
        ExpectPids(new uint[] { 31, 10, 11, 12, 20, 21, 22 }, output, "narrowing the filter keeps existing order");
        ExpectDepths(new int[] { 0, 0, 1, 1, 0, 1, 1 }, output, "narrowed depths");

        // 清空搜索：30、13、32 重新出现（31 回到 30 下面）。已有的行不动，重新出现的行按当前数值插回去：
        // 根是 10(100) 20 30(60) 40，13(200) 插在 11(300) 和 12 之间… 12 已经涨到 999 但排在原位，所以 13 落在 12 后面。
        flattener.Flatten(nodes, nodes.Length, collapsed, output, null, new TreeOrderOptions(sort, values, null));
        ExpectPids(new uint[] { 10, 11, 12, 13, 20, 21, 22, 30, 31, 32, 40 }, output, "widening the filter inserts reappearing rows");
    }

    private static void TreeSiblingOrderReappearingRowsResort()
    {
        // 折叠掉的行没有位置记录。整组都是重新出现的，没有原顺序可保留，按当前数值整组排。
        NodeRef[] nodes = ForestNodes();
        NodeOrderValues[] values = ForestValues();
        var flattener = new TreeFlattener();
        var output = new List<FlatNode>();
        var collapsed = new HashSet<ProcKey>();
        TreeOrderOptions options = new(new SortState("MemoryMb", ListSortDirection.Descending), values, null);

        flattener.Flatten(nodes, nodes.Length, collapsed, output, null, options);
        SetMemory(values, 12, 999);

        collapsed.Add(new ProcKey(10, 1));
        flattener.Flatten(nodes, nodes.Length, collapsed, output, null, options);
        ExpectPids(new uint[] { 10, 20, 21, 22, 30, 31, 32, 40 }, output, "collapsed");

        collapsed.Clear();
        flattener.Flatten(nodes, nodes.Length, collapsed, output, null, options);
        ExpectPids(new uint[] { 10, 12, 11, 13, 20, 21, 22, 30, 31, 32, 40 }, output, "reappearing rows are re-sorted by column");
    }

    private static void TreeSiblingOrderAfterParentExit()
    {
        // 父进程 10 退出后，它的子进程 11、13、12 被提升为根：它们一直可见，
        // 于是带着旧组（10 的子节点组）里的旧位置进入根这一组。
        NodeRef[] nodes = ForestNodes();
        NodeOrderValues[] values = ForestValues();
        var flattener = new TreeFlattener();
        var output = new List<FlatNode>();
        var collapsed = new HashSet<ProcKey>();
        var sort = new SortState("MemoryMb", ListSortDirection.Descending);

        flattener.Flatten(nodes, nodes.Length, collapsed, output, null, new TreeOrderOptions(sort, values, null));
        ExpectPids(new uint[] { 10, 11, 13, 12, 20, 21, 22, 30, 31, 32, 40 }, output, "before the parent exits");

        // 让“老成员的原顺序”与“当前数值顺序”不一致：20 掉到 10 MB，40 涨到 500 MB。
        // 顺序不是实时的，已有根仍按 20、30、40 排；如果修复前把 20 或 40 当成新成员按数值重插，
        // 40 会跳到最前、20 会被挤到后面，老成员之间的相对顺序就变了。
        SetMemory(values, 20, 10);
        SetMemory(values, 40, 500);

        NodeRef[] orphans = nodes.Where(n => n.Key.Pid != 10).ToArray();
        NodeOrderValues[] orphanValues = values.Where((v, i) => nodes[i].Key.Pid != 10).ToArray();

        flattener.Flatten(orphans, orphans.Length, collapsed, output, null,
            new TreeOrderOptions(sort, orphanValues, null));

        // 原有根 20(10)、30(60)、40(500) 的相对顺序原样不动（数值变了也不实时重排）；
        // 被提升的 11(300)、13(200)、12(50) 算作这一组的新成员，按 PID 顺序逐个按当前数值插进去：
        // 11、12 插在 20 前面，13 再插到 12 前面，于是根的顺序是 11、13、12、20、30、40。
        // 修复前它们占着旧位置，40 会被当成新成员跳到最前、20 被挤到后面。
        ExpectPids(
            new uint[] { 11, 13, 12, 20, 21, 22, 30, 31, 32, 40 },
            output,
            "promoted orphans join as new members");
        ExpectDepths(new int[] { 0, 0, 0, 0, 1, 1, 0, 1, 2, 0 }, output, "promoted depths");
    }

    private static void TreeSiblingOrderWhenFilterWidens()
    {
        NodeRef[] nodes = ForestNodes();
        NodeOrderValues[] values = ForestValues();
        var flattener = new TreeFlattener();
        var output = new List<FlatNode>();
        var collapsed = new HashSet<ProcKey>();
        var sort = new SortState("MemoryMb", ListSortDirection.Descending);

        // 只看含 "o" 的行：31 的父进程 30 不匹配，31 升为根；11、12 在 10 下面，21、22 在 20 下面。
        flattener.Flatten(nodes, nodes.Length, collapsed, output, null, new TreeOrderOptions(sort, values, "o"));
        ExpectPids(new uint[] { 31, 10, 11, 12, 20, 21, 22 }, output, "narrow filter");

        // 换成 "e"：30 重新出现，一直可见的 31 挂回 30 下面（深度 1）；同时 10 不再匹配，
        // 一直可见的 11、12 被提升为根。30 的子节点组整组都是换过组的成员（30 消失时它们
        // 都被提升为根），组里没有老成员，所以按当前数值整组排；根这一组只保留一直可见的
        // 20，其余新成员按数值插进去。旧位置真正会造成乱序的是“组里还有老成员”的场合，
        // 见 TreeSiblingOrderAfterParentExit。
        flattener.Flatten(nodes, nodes.Length, collapsed, output, null, new TreeOrderOptions(sort, values, "e"));
        ExpectPids(new uint[] { 11, 13, 20, 21, 30, 31 }, output, "widened filter");
        ExpectDepths(new int[] { 0, 0, 0, 1, 0, 1 }, output, "widened depths");
    }

    private static void TreeSiblingOrderPromotedRowWithLatePosition()
    {
        // 换组节点的旧位置本来就晚于本组所有老成员：修复前后都该落在最后，再按当前数值插进去。
        // 这条特征化用例防止“把旧位置一律作废”的修法改变这种正常路径。
        NodeRef[] nodes = Nodes((1, 0), (2, 0), (3, 0), (4, 3));
        var values = new[]
        {
            new NodeOrderValues("a", 0, 100, 0),
            new NodeOrderValues("b", 0, 90, 0),
            new NodeOrderValues("p", 0, 10, 0),
            new NodeOrderValues("x", 0, 95, 0),
        };

        var flattener = new TreeFlattener();
        var output = new List<FlatNode>();
        var collapsed = new HashSet<ProcKey>();
        var sort = new SortState("MemoryMb", ListSortDirection.Descending);

        flattener.Flatten(nodes, nodes.Length, collapsed, output, null, new TreeOrderOptions(sort, values, null));
        ExpectPids(new uint[] { 1, 2, 3, 4 }, output, "before the parent exits");

        // 3 退出：4 升为根，旧位置是上一帧的最后一行（比 1、2 都晚）。
        NodeRef[] promoted = nodes.Where(n => n.Key.Pid != 3).ToArray();
        NodeOrderValues[] promotedValues = values.Where((v, i) => nodes[i].Key.Pid != 3).ToArray();

        flattener.Flatten(promoted, promoted.Length, collapsed, output, null,
            new TreeOrderOptions(sort, promotedValues, null));

        // 1、2 的相对顺序不变；4(95) 是这一组的新成员，按数值插在 1(100) 和 2(90) 之间。
        ExpectPids(new uint[] { 1, 4, 2 }, output, "late promoted row is inserted by value");
        ExpectDepths(new int[] { 0, 0, 0 }, output, "late promoted depths");
    }

    private static void TreeSiblingSortLargeGroups()
    {
        // 300 个子进程：超过插入排序的阈值，走堆排序路径。根仍然在最前，子进程仍然紧随其后。
        const int count = 300;
        var random = new Random(7);
        var nodes = new NodeRef[count + 1];
        var values = new NodeOrderValues[count + 1];

        nodes[0] = new NodeRef(new ProcKey(1, 1), 0);
        values[0] = new NodeOrderValues("root", 0, 0, 0);

        for (int i = 0; i < count; i++)
        {
            // 内存只取一位小数，故意制造大量同值，顺带检查同值时按 PID 升序。
            nodes[i + 1] = new NodeRef(new ProcKey((uint)(i + 2), 1), 1);
            values[i + 1] = new NodeOrderValues("c", 0, Math.Round(random.NextDouble() * 20, 1), 0);
        }

        foreach (ListSortDirection direction in new[] { ListSortDirection.Ascending, ListSortDirection.Descending })
        {
            var output = new List<FlatNode>();
            new TreeFlattener().Flatten(
                nodes, nodes.Length, new HashSet<ProcKey>(), output, null,
                new TreeOrderOptions(new SortState("MemoryMb", direction), values, null));

            Equal(count + 1, output.Count, "large group row count");
            Equal(1, (int)output[0].Key.Pid, "large group root first");

            // 子进程 PID = 节点下标 + 1，所以取值表下标是 PID - 1。
            for (int i = 2; i < output.Count; i++)
            {
                double previous = values[output[i - 1].Key.Pid - 1].MemoryMb;
                double current = values[output[i].Key.Pid - 1].MemoryMb;

                bool ordered = direction == ListSortDirection.Descending ? previous >= current : previous <= current;
                True(ordered, $"memory {direction} breaks at row {i}: {previous} then {current}");

                // 同值时 PID 升序，与方向无关。
                if (previous == current)
                    True(output[i - 1].Key.Pid < output[i].Key.Pid, $"tie order breaks at row {i}");
            }
        }
    }

    private static void SiblingSortMatchesLinqOracle()
    {
        // 用 LINQ 独立算一遍预期顺序，覆盖每一列、两个方向、插入排序和堆排序两条路径，
        // 以及 64/65 这个阈值边界。数据里刻意放大量重复值。
        var random = new Random(2026);
        string[] names = { "svchost", "chrome", "Code", "edge", string.Empty };
        string?[] keys = { null, "Name", "Pid", "ParentPid", "CpuPercent", "MemoryMb", "HandleCount" };

        static uint[] Oracle<T>(
            int[] indices, Func<int, T> keyOf, IComparer<T> keyComparer,
            ListSortDirection direction, NodeRef[] nodes)
        {
            IOrderedEnumerable<int> ordered = direction == ListSortDirection.Ascending
                ? Enumerable.OrderBy(indices, keyOf, keyComparer)
                : Enumerable.OrderByDescending(indices, keyOf, keyComparer);

            // 方向只作用于排序列；同值按 PID、创建时间升序。
            return ordered
                .ThenBy(i => nodes[i].Key.Pid)
                .ThenBy(i => nodes[i].Key.CreateTime)
                .Select(i => nodes[i].Key.Pid)
                .ToArray();
        }

        foreach (int size in new[] { 2, 3, 17, 63, 64, 65, 66, 200, 301 })
        {
            var nodes = new NodeRef[size];
            var values = new NodeOrderValues[size];

            for (int i = 0; i < size; i++)
            {
                nodes[i] = new NodeRef(new ProcKey((uint)(i + 1), random.Next(1, 5)), (uint)random.Next(0, 3));
                values[i] = new NodeOrderValues(
                    names[random.Next(names.Length)],
                    random.Next(0, 4),
                    random.Next(0, 6),
                    (uint)random.Next(0, 4));
            }

            int[] indices = Enumerable.Range(0, size).ToArray();
            var comparer = new SiblingComparer();

            foreach (string? key in keys)
            {
                foreach (ListSortDirection direction in new[] { ListSortDirection.Ascending, ListSortDirection.Descending })
                {
                    uint[] expected = key switch
                    {
                        "Pid" => Oracle(indices, i => nodes[i].Key.Pid, Comparer<uint>.Default, direction, nodes),
                        "ParentPid" => Oracle(indices, i => nodes[i].ParentPid, Comparer<uint>.Default, direction, nodes),
                        "CpuPercent" => Oracle(indices, i => values[i].CpuPercent, Comparer<double>.Default, direction, nodes),
                        "MemoryMb" => Oracle(indices, i => values[i].MemoryMb, Comparer<double>.Default, direction, nodes),
                        "HandleCount" => Oracle(indices, i => values[i].HandleCount, Comparer<uint>.Default, direction, nodes),
                        _ => Oracle(indices, i => values[i].Name, StringComparer.OrdinalIgnoreCase, direction, nodes),
                    };

                    // 被排序的区间放在数组中段，两头留哨兵：区间外不能被动到。
                    const int start = 5;
                    int[] actual = Enumerable.Repeat(-1, start + size + 3).ToArray();
                    Array.Copy(indices, 0, actual, start, size);

                    comparer.Configure(new SortState(key, direction), nodes, values);
                    comparer.Sort(actual, start, size);

                    string what = $"size={size} key={key ?? "(default)"} {direction}";
                    EqualText(string.Join(',', expected), string.Join(',', actual.Skip(start).Take(size).Select(i => nodes[i].Key.Pid)), what);
                    True(actual.Take(start).Concat(actual.Skip(start + size)).All(v => v == -1), $"{what}: range outside untouched");
                }
            }
        }
    }

    private static void VisibleListSyncForcedReplace()
    {
        var byKey = new Dictionary<ProcKey, TestRow>();

        TestRow Resolve(ProcKey k)
        {
            if (!byKey.TryGetValue(k, out TestRow? row))
                byKey[k] = row = new TestRow(k);
            return row;
        }

        var rows = new List<TestRow> { Resolve(new(1, 1)), Resolve(new(2, 1)), Resolve(new(3, 1)) };
        int resets = 0;

        void ReplaceAll(IList<TestRow> next)
        {
            resets++;
            rows.Clear();
            foreach (TestRow row in next) rows.Add(row);
        }

        var scratch = new HashSet<ProcKey>();
        var bulk = new List<TestRow>();

        // 数量相同、整体换序：不强制时走逐条移动，一次 Reset 都不该发。
        VisibleListSync.Apply(
            rows, new List<ProcKey> { new(3, 1), new(2, 1), new(1, 1) }, r => r.Key, Resolve, scratch,
            bulkBuffer: bulk, replaceAll: ReplaceAll);
        Equal(0, resets, "same count does not reset on its own");
        ExpectRowPids(new uint[] { 3, 2, 1 }, rows, "incremental reorder");

        // 强制时整表替换一次，顺序与目标序列一致。
        VisibleListSync.Apply(
            rows, new List<ProcKey> { new(1, 1), new(2, 1), new(3, 1) }, r => r.Key, Resolve, scratch,
            bulkBuffer: bulk, replaceAll: ReplaceAll, forceReplaceAll: true);
        Equal(1, resets, "forced replace resets once");
        ExpectRowPids(new uint[] { 1, 2, 3 }, rows, "forced replace order");
    }

    // ---------------- 辅助 ----------------

    private static TreeOrderOptions DefaultOrder() => new(SortState.Empty, ForestValues(), null);

    private static TreeOrderOptions Sorted(string key, ListSortDirection direction) =>
        new(new SortState(key, direction), ForestValues(), null);

    private static NodeRef[] ForestNodes() =>
        Forest.Select(f => new NodeRef(new ProcKey(f.Pid, 1), f.Parent)).ToArray();

    private static NodeOrderValues[] ForestValues() =>
        Forest.Select(f => new NodeOrderValues(f.Name, f.Cpu, f.Mem, f.Handles)).ToArray();

    private static List<FlatNode> FlattenOrdered(
        TreeOrderOptions options,
        HashSet<ProcKey>? collapsed = null,
        HashSet<ProcKey>? parents = null)
    {
        NodeRef[] nodes = ForestNodes();
        var output = new List<FlatNode>(nodes.Length);
        new TreeFlattener().Flatten(nodes, nodes.Length, collapsed ?? new HashSet<ProcKey>(), output, parents, options);
        return output;
    }

    private static void ExpectTree(uint[] pids, int[] depths, List<FlatNode> actual)
    {
        ExpectPids(pids, actual, "order");
        ExpectDepths(depths, actual, "depth");
    }

    /// <summary>把 HasChildren 序列写成 + / -，一眼能看出展开箭头该出现在哪。</summary>
    private static string Flags(List<FlatNode> flat) =>
        string.Concat(flat.Select(n => n.HasChildren ? '+' : '-'));

    private static string ParentPids(HashSet<ProcKey> parents) =>
        string.Join(',', parents.Select(k => k.Pid).OrderBy(p => p));

    private static int IndexOfPid(uint pid) => Array.FindIndex(Forest, f => f.Pid == pid);

    /// <summary>取值表是不可变记录，改一列要整条替换。</summary>
    private static void SetMemory(NodeOrderValues[] values, uint pid, double memoryMb) =>
        values[IndexOfPid(pid)] = values[IndexOfPid(pid)] with { MemoryMb = memoryMb };
}
