using System.Diagnostics;

namespace TaskMgrLite.Core;

/// <summary>
/// --diag-bench：VisibleListSync 在 5000 节点、每帧全量乱序重排下的真实开销基准。
///
/// 这是一次性压测，不是门禁——没有 pass/fail 阈值，只打印 p50/p99 耗时和分配字节数，
/// 供人工比对 BACKLOG.md #2 的验收标准（单次 Apply p99 < 50ms，且不产生几十 MB 分配）。
/// 不修改 VisibleListSync 本身，只是把它放进贴近真实场景的驱动循环里压测。
///
/// 场景选择：VisibleListSync.Apply 只认 desiredKeys 的顺序，不关心这些 key 是来自
/// 树形展开还是平铺列表——上游（TreeFlattener / 平铺排序）产出的只是一份 key 序列。
/// 所以直接构造 5000 个稳定 key 做“已展开”的目标序列，就覆盖了树形全展开和平铺模式
/// 共用的同一条 Diff 路径，不需要在这里重建完整的树结构。
///
/// 数量保持不变（5000 对 5000）是故意的：VisibleListSync 的 bulkThreshold 规则会在
/// 数量差超过 32 时整体 ReplaceAll（走 Reset，不是本次要测的逐条路径）；每轮只打乱
/// 顺序、不增删，才能强制走到最坏情形的逐条 RemoveAt/Insert 路径。
/// </summary>
public static class ListSyncBenchmark
{
    private const int NodeCount = 5000;
    private const int Iterations = 200;

    private sealed class BenchRow
    {
        public BenchRow(ProcKey key) => Key = key;
        public ProcKey Key { get; }
    }

    public static int Run()
    {
        var random = new Random(20261206);

        // pid 从 4 开始，避开 0(Idle)/4(System) 的语义占位，和真实进程表的习惯一致。
        var keys = new List<ProcKey>(NodeCount);
        for (int i = 0; i < NodeCount; i++)
            keys.Add(new ProcKey((uint)(i + 4), i));

        var rows = new List<BenchRow>(NodeCount);
        var byKey = new Dictionary<ProcKey, BenchRow>(NodeCount);
        var scratch = new HashSet<ProcKey>(NodeCount);
        var bulkBuffer = new List<BenchRow>(NodeCount);

        BenchRow Resolve(ProcKey k)
        {
            if (!byKey.TryGetValue(k, out BenchRow? row))
            {
                row = new BenchRow(k);
                byKey[k] = row;
            }

            return row;
        }

        void ReplaceAll(IList<BenchRow> list)
        {
            rows.Clear();
            rows.AddRange(list);
        }

        // 首帧：从空到 5000，数量差超过 bulkThreshold，会走 ReplaceAll(Reset)，
        // 这一步不是本次要测的路径，只用来建立初始状态。
        VisibleListSync.Apply(rows, keys, r => r.Key, Resolve, scratch,
            bulkThreshold: 32, bulkBuffer: bulkBuffer, replaceAll: ReplaceAll);

        if (rows.Count != NodeCount)
        {
            Log.WriteLine($"[diag-bench] FAIL setup: expected {NodeCount} rows, got {rows.Count}");
            return 1;
        }

        var shuffled = new List<ProcKey>(keys);
        var elapsedMs = new double[Iterations];
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        long maxSingleIterAlloc = 0;

        for (int iter = 0; iter < Iterations; iter++)
        {
            Shuffle(shuffled, random);

            long before = GC.GetAllocatedBytesForCurrentThread();
            long startTicks = Stopwatch.GetTimestamp();

            VisibleListSync.Apply(rows, shuffled, r => r.Key, Resolve, scratch,
                bulkThreshold: 32, bulkBuffer: bulkBuffer, replaceAll: ReplaceAll);

            elapsedMs[iter] = (Stopwatch.GetTimestamp() - startTicks) * 1000.0 / Stopwatch.Frequency;

            long allocThisIter = GC.GetAllocatedBytesForCurrentThread() - before;
            if (allocThisIter > maxSingleIterAlloc)
                maxSingleIterAlloc = allocThisIter;

            if (rows.Count != NodeCount)
            {
                Log.WriteLine($"[diag-bench] FAIL iter {iter}: row count drifted to {rows.Count}");
                return 1;
            }
        }

        long totalAllocated = GC.GetAllocatedBytesForCurrentThread() - allocBefore;

        Array.Sort(elapsedMs);
        double p50 = elapsedMs[Iterations / 2];
        int p99Index = Math.Min(Iterations - 1, (int)(Iterations * 0.99));
        double p99 = elapsedMs[p99Index];
        double max = elapsedMs[^1];

        Log.WriteLine($"[diag-bench] VisibleListSync full-shuffle diff: nodes={NodeCount} iterations={Iterations}");
        Log.WriteLine($"[diag-bench] latency p50={p50:F3}ms p99={p99:F3}ms max={max:F3}ms");
        Log.WriteLine(
            $"[diag-bench] allocation total={totalAllocated / 1024.0:F1}KB " +
            $"avg/iter={totalAllocated / (double)Iterations / 1024.0:F1}KB " +
            $"max-single-iter={maxSingleIterAlloc / 1024.0:F1}KB");

        return 0;
    }

    private static void Shuffle(List<ProcKey> list, Random random)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }
}
