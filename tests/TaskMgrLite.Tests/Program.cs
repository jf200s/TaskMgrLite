using TaskMgrLite.Core;

namespace TaskMgrLite.Tests;

/// <summary>
/// 独立测试 / 诊断 runner。不引入 xUnit、MSTest 等第三方框架，
/// 断言与用例仍由 SelfTest.* / *Diagnostics 自带，保持零 NuGet 依赖。
///
/// 用法：
///   TaskMgrLite.Tests.exe --selftest
///   TaskMgrLite.Tests.exe --diag-perf
///   TaskMgrLite.Tests.exe --diag-round3
///   TaskMgrLite.Tests.exe --diag-round4
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        bool selftest = HasFlag(args, "--selftest");
        bool diagRound3 = HasFlag(args, "--diag-round3");
        bool diagRound4 = HasFlag(args, "--diag-round4");
        bool diagPerf = HasFlag(args, "--diag-perf");

        if (!selftest && !diagRound3 && !diagRound4 && !diagPerf)
        {
            Console.Error.WriteLine(
                "usage: TaskMgrLite.Tests.exe --selftest | --diag-perf | --diag-round3 | --diag-round4");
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
