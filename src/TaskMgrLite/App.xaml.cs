using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Windows;
using System.Windows.Threading;
using TaskMgrLite.Core;
using TaskMgrLite.ViewModels;

namespace TaskMgrLite;

public partial class App : Application
{
    public App()
    {
        // 首轮跑起来最怕「闪退但没有信息」，先把异常落到 run.log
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

        // 测试/诊断代码已拆分到 tests\TaskMgrLite.Tests，发布包不再包含。
        // 这里显式报错退出，避免旧脚本以为仍在当前 exe 里跑测试。
        if (HasTestModeFlag(e.Args))
        {
            Log.Initialize(attachConsole: true);
            Log.WriteLine("[boot] 测试/诊断模式已移至 TaskMgrLite.Tests.exe，请运行独立测试工程");
            Log.Flush();
            // 显式写入进程退出码，避免只依赖 Shutdown 参数在关闭路径中的传递。
            Environment.ExitCode = 2;
            Shutdown(2);
            return;
        }

        // 只在 --stats 时接管控制台，--probe-exit 静默跑，避免污染启动测量输出
        Log.Initialize(attachConsole: stats);

        Log.WriteLine($"[boot] args=[{string.Join(' ', e.Args)}]");
        Log.WriteLine($"[boot] os={Environment.OSVersion.VersionString} arch={RuntimeInformation.ProcessArchitecture} cores={Environment.ProcessorCount}");
        Log.WriteLine($"[boot] runtime={RuntimeInformation.FrameworkDescription} version={Environment.Version}");
        // 这条用来判断 R2R 镜像在这台机器上到底会不会被采用
        Log.WriteLine($"[boot] avx2={Avx2.IsSupported} avx512f={Avx512F.IsSupported} vector256={Vector256.IsHardwareAccelerated}");

        UiState? restore = null;
        string? restorePath = GetOptionValue(e.Args, "--restore-ui=");
        if (restorePath is not null)
        {
            restore = UiStateStore.TryLoad(restorePath);
            Log.WriteLine(restore is null
                ? "[boot] restore-ui ignored"
                : "[boot] restore-ui loaded");
        }

        StartupProbe.Begin();

        var vm = new MainViewModel(useRealData: real, stats: stats, probeExit: probeExit, restore: restore);
        StartupProbe.Mark("vm-created");

        var window = new MainWindow { DataContext = vm };
        window.Closed += (_, _) => vm.Dispose();
        StartupProbe.Mark("window-created");

        this.MainWindow = window;
        window.Loaded += (_, _) =>
        {
            StartupProbe.Mark("window-loaded");
            vm.Start();   // 真实模式下，数据就绪由第一份快照应用时标记

            // 等首帧渲染完再数一次可视化树里的行容器
            window.Dispatcher.BeginInvoke(
                DispatcherPriority.ApplicationIdle,
                new Action(window.LogUiDiagnostics));
        };

        // 之前漏了这一行，所以日志里一直没有 first-frame-ms
        StartupProbe.Attach(window);

        window.Show();
        StartupProbe.Mark("show-returned");
    }

    private static bool HasFlag(string[] args, string flag) =>
        args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));

    /// <summary>原测试/诊断入口现在只用于提示迁移，真正的实现在独立测试工程。</summary>
    private static bool HasTestModeFlag(string[] args) =>
        HasFlag(args, "--selftest") ||
        HasFlag(args, "--diag-perf") ||
        HasFlag(args, "--diag-round3") ||
        HasFlag(args, "--diag-round4");

    /// <summary>取 --key=value 形式的参数值；没有或为空时返回 null。</summary>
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
    /// 数据源选择：默认真实数据（双击即用），只有显式 --fake 才进入假数据压测模式。
    /// --real 仍然有效，作为显式声明；同时给出 --real 和 --fake 时以 --real 为准，
    /// 免得旧快捷方式因为多带一个 --fake 就悄悄变成假数据。
    /// </summary>
    internal static bool ResolveUseRealData(string[] args) =>
        HasFlag(args, "--real") || !HasFlag(args, "--fake");
}
