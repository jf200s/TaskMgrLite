using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Windows;
using System.Windows.Threading;
using TaskMgrLite.Core;
using TaskMgrLite.Diagnostics;
using TaskMgrLite.ViewModels;

namespace TaskMgrLite;

public partial class App : Application
{
    public App()
    {
        // 捕获线程异常和域异常，没有窗口的情况下也把异常写到 run.log
        DispatcherUnhandledException += (_, args) =>
        {
            Log.WriteLine("[fatal] " + args.Exception);
            Log.Flush();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            Log.WriteLine("[fatal-domain] " + args.ExceptionObject);
            Log.Flush();
        };
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Flush();
        base.OnExit(e);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        bool stats = HasFlag(e.Args, "--stats");
        bool real = ResolveUseRealData(e.Args);
        bool probeExit = HasFlag(e.Args, "--probe-exit");

        // 自检/诊断逻辑已迁移到 tests\TaskMgrLite.Tests，发布 exe 不再承载它们。
        // 命中旧参数时打印迁移提示并退出，由脚本或用户切到测试 exe。
        if (HasTestModeFlag(e.Args))
        {
            Log.Initialize(attachConsole: true);
            Log.WriteLine("[boot] 自检/诊断模式已迁移至 TaskMgrLite.Tests.exe，主程序只做迁移提示");
            Log.Flush();
            // 显式写退出码，避免只靠 Shutdown 参数在关闭路径中的传递差异。
            Environment.ExitCode = 2;
            Shutdown(2);
            return;
        }

        bool diagSearch = HasFlag(e.Args, "--diag-search");
        bool diagSearchRestore = HasFlag(e.Args, "--diag-search-restore");
        bool diagSearchEmpty = HasFlag(e.Args, "--diag-search-empty");
        // empty 模式必须 0 行，没显式给 --diag-term= 时默认词必须保证不匹配，不能用 svchost。
        string diagTerm = GetOptionValue(e.Args, "--diag-term=")
            ?? (diagSearchEmpty ? SearchScrollDiagnostics.NoMatchTerm : "svchost");

        // 只有统计/搜索回归模式才接管控制台（--probe-exit 保持默认，不污染输出）；
        // --diag-bench 已归入 HasTestModeFlag，不再在这里判断。
        Log.Initialize(attachConsole: stats || diagSearch || diagSearchRestore || diagSearchEmpty);

        Log.WriteLine($"[boot] args=[{string.Join(' ', e.Args)}]");
        Log.WriteLine($"[boot] os={Environment.OSVersion.VersionString} arch={RuntimeInformation.ProcessArchitecture} cores={Environment.ProcessorCount}");
        Log.WriteLine($"[boot] runtime={RuntimeInformation.FrameworkDescription} version={Environment.Version}");
        // 启动期顺手判断 R2R 向量化基线的后台发布机器会不会被裁剪
        Log.WriteLine($"[boot] avx2={Avx2.IsSupported} avx512f={Avx512F.IsSupported} vector256={Vector256.IsHardwareAccelerated}");

        UiState? restore = null;

        if (diagSearchRestore)
        {
            // 回归：用真实 UiStateStore 落一份“非空 + 平铺”的恢复状态，走完整读写路径。
            var seeded = new UiState(
                diagTerm, ProcessViewMode.Flat, Array.Empty<ProcKey>(), DateTime.UtcNow,
                SortKey: null, SortDirection: ListSortDirection.Ascending);
            string seededPath = UiStateStore.Save(seeded);
            restore = UiStateStore.TryLoad(seededPath);
            Log.WriteLine(restore is null
                ? "[boot] diag-search-restore seed failed"
                : $"[boot] diag-search-restore seeded search={diagTerm}");
        }
        else
        {
            string? restorePath = GetOptionValue(e.Args, "--restore-ui=");
            if (restorePath is not null)
            {
                restore = UiStateStore.TryLoad(restorePath);
                Log.WriteLine(restore is null
                    ? "[boot] restore-ui ignored"
                    : "[boot] restore-ui loaded");
            }
        }

        StartupProbe.Begin();

        AppSettings settings = AppSettingsStore.Load();
        var vm = new MainViewModel(
            useRealData: real,
            stats: stats,
            probeExit: probeExit,
            restore: restore,
            settings: settings);
        StartupProbe.Mark("vm-created");

        // 首份进程快照与 MainWindow 的 XAML 初始化并行；Loaded 里的 Start 仍负责统计和探针收尾。
        vm.StartData();

        var window = new MainWindow { DataContext = vm };
        window.Closed += (_, _) => vm.Dispose();
        StartupProbe.Mark("window-created");

        this.MainWindow = window;
        window.Loaded += (_, _) =>
        {
            StartupProbe.Mark("window-loaded");
            vm.Start();   // 真实模式下，数据就绪才有第一份可响应的时间戳
            vm.ApplyLatestSnapshot();   // 提前采集若已产出快照，直接应用，不再空等一次 Dispatcher 回合。
            window.ScheduleDeferredProcessColumns();

            if (diagSearch || diagSearchRestore || diagSearchEmpty)
            {
                SearchScrollDiagnostics.Run(window, vm, diagSearchRestore, diagSearchEmpty, diagTerm);
                return;
            }

            // 等首帧渲染完再做一次可视化诊断的输出。
            window.Dispatcher.BeginInvoke(
                DispatcherPriority.ApplicationIdle,
                new Action(window.LogUiDiagnostics));
        };

        // 之前漏掉这一行，启动日志里一直没有 first-frame-ms
        StartupProbe.Attach(window);

        window.Show();
        StartupProbe.Mark("show-returned");
    }

    private static bool HasFlag(string[] args, string flag) =>
        args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));

    /// <summary>原自检/诊断参数，命中时只打印迁移提示，真正实现在独立测试工程。</summary>
    private static bool HasTestModeFlag(string[] args) =>
        HasFlag(args, "--selftest") ||
        HasFlag(args, "--diag-perf") ||
        HasFlag(args, "--diag-round3") ||
        HasFlag(args, "--diag-round4") ||
        HasFlag(args, "--diag-bench");

    /// <summary>取 --key=value 形式的参数值，没有或为空时返回 null。</summary>
    private static string? GetOptionValue(string[] args, string prefix)
    {
        foreach (string arg in args)
        {
            if (!arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;

            string value = arg[prefix.Length..].Trim();
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
                value = value[1..^1];

            return value.Length == 0 ? null : value;
        }

        return null;
    }

    /// <summary>
    /// 数据源选择：默认真实数据（双向兼容），只有显式 --fake 才进入假数据压测模式。
    /// --real 仍然有效（作为显式参数，同时给了 --real 和 --fake 时以 --real 为准，
    /// 保留旧快捷方式行为：未加任何参数时默认跑真实数据）。
    /// </summary>
    internal static bool ResolveUseRealData(string[] args) =>
        HasFlag(args, "--real") || !HasFlag(args, "--fake");
}
