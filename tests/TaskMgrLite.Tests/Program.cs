using TaskMgrLite.Core;

namespace TaskMgrLite.Tests;

/// <summary>
/// 自检与诊断 runner，不依赖 xUnit、MSTest 等测试框架：
/// 跑的是主程序的 SelfTest.* / *Diagnostics 本身，没有新增 NuGet 依赖。
///
/// 用法：
///   TaskMgrLite.Tests.exe --selftest
///   TaskMgrLite.Tests.exe --diag-perf
///   TaskMgrLite.Tests.exe --diag-round3
///   TaskMgrLite.Tests.exe --diag-round4
///   TaskMgrLite.Tests.exe --diag-bench
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        bool selftest = HasFlag(args, "--selftest");
        bool diagRound3 = HasFlag(args, "--diag-round3");
        bool diagRound4 = HasFlag(args, "--diag-round4");
        bool diagPerf = HasFlag(args, "--diag-perf");
        bool diagBench = HasFlag(args, "--diag-bench");
        bool diagFlatten = HasFlag(args, "--diag-flatten");

        if (!selftest && !diagRound3 && !diagRound4 && !diagPerf && !diagBench && !diagFlatten)
        {
            Console.Error.WriteLine(
                "usage: TaskMgrLite.Tests.exe --selftest | --diag-perf | --diag-round3 | --diag-round4 | --diag-bench | --diag-flatten");
            return 2;
        }

        Log.Initialize(attachConsole: true);

        int failed;
        try
        {
            if (selftest)
                failed = SelfTest.Run();
            else if (diagRound3)
                failed = Round3Diagnostics.Run();
            else if (diagRound4)
                failed = Round4Diagnostics.Run();
            else if (diagBench)
                failed = ListSyncBenchmark.Run();
            else if (diagFlatten)
                failed = FlattenBenchmark.Run();
            else
                failed = PerfDiagnostics.Run();
        }
        catch (Exception ex)
        {
            Log.WriteLine("[test] SUITE FAILED " + ex);
            failed = 99;
        }

        Log.Flush();
        return failed;
    }

    private static bool HasFlag(string[] args, string flag) =>
        args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));
}
