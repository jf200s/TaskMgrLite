using System.Diagnostics;

namespace TaskMgrLite.Core;

/// <summary>
/// --diag-flatten：TreeFlattener.Flatten 在真实进程规模下的单帧开销基准。
///
/// 用于回答"每帧展平到底花了多少时间、钱花在哪个阶段"，不设 pass/fail 阈值。
/// 三个阶段分别测量：
///   1. 稳定帧：进程集合不变、无折叠、无搜索、无排序 —— 最常见的稳态
///   2. 排序帧：同上但带同级排序（生产环境默认就带 Values，所以总会排序）
///   3. 搜索帧：带非空搜索词，走 MarkIncluded + 重建森林
///
/// 分配按线程统计，单位字节。
/// </summary>
public static class FlattenBenchmark
{
    private const int NodeCount = 500;
    private const int Iterations = 2000;

    public static int Run()
    {
        var flattener = new TreeFlattener();
        var collapsed = new HashSet<ProcKey>();
        var output = new List<FlatNode>(NodeCount);
        var parentsWithChildren = new HashSet<ProcKey>();

        NodeRef[] nodes = BuildTree(out NodeOrderValues[] values);

        // 预热：让 JIT、数组扩张、字典扩容都先发生，不计入统计
        for (int i = 0; i < 200; i++)
            flattener.Flatten(nodes, NodeCount, collapsed, output, parentsWithChildren);

        Measure("stable (no sort, no filter)", Iterations, () =>
        {
            flattener.Flatten(nodes, NodeCount, collapsed, output, parentsWithChildren);
            return output.Count;
        }, expected: NodeCount);

        var sortOptions = new TreeOrderOptions(SortState.Empty, values, null);
        Measure("sorted by name (production default)", Iterations, () =>
        {
            flattener.Flatten(nodes, NodeCount, collapsed, output, parentsWithChildren, sortOptions);
            return output.Count;
        }, expected: NodeCount);

        var filterOptions = new TreeOrderOptions(SortState.Empty, values, "svchost");
        Measure("filtered by name", Iterations, () =>
        {
            flattener.Flatten(nodes, NodeCount, collapsed, output, parentsWithChildren, filterOptions);
            return output.Count;
        }, expected: -1);

        // 折叠一半子树，测折叠路径
        var halfCollapsed = new HashSet<ProcKey>();
        for (int i = 0; i < NodeCount; i += 2)
            halfCollapsed.Add(nodes[i].Key);

        Measure("half collapsed", Iterations, () =>
        {
            flattener.Flatten(nodes, NodeCount, halfCollapsed, output, parentsWithChildren);
            return output.Count;
        }, expected: -1);

        return 0;
    }

    private static void Measure(string label, int iterations, Func<int> body, int expected)
    {
        // 先跑一轮，确认输出行数符合预期，避免把"什么都没做"测成很快
        int produced = body();
        if (expected >= 0 && produced != expected)
        {
            Log.WriteLine($"[diag-flatten] FAIL {label}: expected {expected} rows, got {produced}");
            return;
        }

        long maxSingle = 0;
        long startTicks = Stopwatch.GetTimestamp();
        long allocStart = GC.GetAllocatedBytesForCurrentThread();

        for (int i = 0; i < iterations; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            body();
            long delta = GC.GetAllocatedBytesForCurrentThread() - before;
            if (delta > maxSingle) maxSingle = delta;
        }

        double totalMs = (Stopwatch.GetTimestamp() - startTicks) * 1000.0 / Stopwatch.Frequency;
        long totalAlloc = GC.GetAllocatedBytesForCurrentThread() - allocStart;

        Log.WriteLine($"[diag-flatten] {label,-34} rows={produced,4} " +
                      $"per-call={totalMs / iterations:F4}ms " +
                      $"alloc/call={totalAlloc / (double)iterations:F1}B max={maxSingle}B");
    }

    /// <summary>
    /// 造一棵贴近真实的树：约 500 个节点，深度 0-3，
    /// 父进程一定早于子进程创建（否则会被判定为 PID 复用而升为根）。
    /// </summary>
    private static NodeRef[] BuildTree(out NodeOrderValues[] values)
    {
        var nodes = new NodeRef[NodeCount];
        values = new NodeOrderValues[NodeCount];

        // 固定种子，保证每次跑出来的形状一致，便于跨轮对比
        var random = new Random(20270101);
        var candidates = new List<int>(NodeCount);

        for (int i = 0; i < NodeCount; i++)
        {
            uint pid = (uint)(i + 4);
            long createTime = i + 1L;   // 严格递增：保证父创建时间必然早于子

            uint parentPid = 0;
            if (i > 0 && candidates.Count > 0 && random.Next(10) < 7)
                parentPid = nodes[candidates[random.Next(Math.Min(candidates.Count, 40))]].Key.Pid;

            nodes[i] = new NodeRef(new ProcKey(pid, createTime), parentPid);
            values[i] = new NodeOrderValues(
                Name: i % 7 == 0 ? "svchost.exe" : $"proc{i:D3}.exe",
                CpuPercent: random.NextDouble() * 5,
                MemoryMb: random.NextDouble() * 400,
                HandleCount: (uint)random.Next(10, 900));

            candidates.Add(i);
        }

        return nodes;
    }
}
