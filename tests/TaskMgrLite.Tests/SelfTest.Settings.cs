using System.IO;
using TaskMgrLite.Core;
using TaskMgrLite.ViewModels;

namespace TaskMgrLite.Core;

/// <summary>
/// 自定义轮询设置：AppSettings 的归一/校验/解析/持久化，以及 MainViewModel.ApplySettings
/// 是否把新间隔实时下发到进程采集器与网络端口 VM。
/// </summary>
public static partial class SelfTest
{
    private static void AppSettingsDefaultsAndNormalize()
    {
        AppSettings defaults = AppSettings.Default;
        Equal(1000, defaults.ProcessIntervalMs, "default process interval");
        Equal(500, defaults.NetworkIntervalMs, "default network interval");
        Equal(1000, defaults.PerformanceIntervalMs, "default performance interval");

        AppSettings clamped = new AppSettings(0, 50, 99_999).Normalize();
        Equal(AppSettings.DefaultProcessIntervalMs, clamped.ProcessIntervalMs, "zero falls back to default");
        Equal(AppSettings.MinIntervalMs, clamped.NetworkIntervalMs, "below minimum clamps to minimum");
        Equal(AppSettings.MaxIntervalMs, clamped.PerformanceIntervalMs, "above maximum clamps to maximum");

        AppSettings negative = new AppSettings(-5, -1, -100).Normalize();
        Equal(AppSettings.DefaultProcessIntervalMs, negative.ProcessIntervalMs, "negative process falls back");
        Equal(AppSettings.DefaultNetworkIntervalMs, negative.NetworkIntervalMs, "negative network falls back");
        Equal(AppSettings.DefaultPerformanceIntervalMs, negative.PerformanceIntervalMs, "negative performance falls back");

        Equal(250, AppSettings.NormalizeInterval(250, AppSettings.DefaultProcessIntervalMs), "in-range kept");
        Equal(200, AppSettings.NormalizeInterval(200, AppSettings.DefaultProcessIntervalMs), "min boundary kept");
        Equal(10_000, AppSettings.NormalizeInterval(10_000, AppSettings.DefaultProcessIntervalMs), "max boundary kept");
    }

    private static void AppSettingsTypedValidation()
    {
        True(AppSettings.TryCreate(200, 500, 10_000, out AppSettings created, out string? error), "boundaries accepted");
        True(error is null, "no error for valid settings");
        Equal(200, created.ProcessIntervalMs, "created process interval");
        Equal(500, created.NetworkIntervalMs, "created network interval");
        Equal(10_000, created.PerformanceIntervalMs, "created performance interval");

        True(!AppSettings.TryCreate(199, 500, 1000, out _, out string? processError), "process below min rejected");
        True(processError is not null && processError.Contains("200", StringComparison.Ordinal), "process error mentions range");

        True(!AppSettings.TryCreate(1000, 10_001, 1000, out _, out string? networkError), "network above max rejected");
        True(networkError is not null, "network error reported");

        True(!AppSettings.TryCreate(1000, 500, 0, out _, out string? perfError), "performance zero rejected");
        True(perfError is not null, "performance error reported");

        True(AppSettings.TryParse("1000", " 500 ", "1000", out AppSettings parsed, out error), "text parse trims and accepts");
        Equal(1000, parsed.ProcessIntervalMs, "parsed process");
        Equal(500, parsed.NetworkIntervalMs, "parsed network");

        True(!AppSettings.TryParse("abc", "500", "1000", out _, out string? parseError), "non-numeric rejected");
        True(parseError is not null, "parse error reported");
        True(!AppSettings.TryParse("", "500", "1000", out _, out _), "empty rejected");
    }

    private static void AppSettingsStoreRoundTrip()
    {
        string root = NewTempRoot();
        try
        {
            string path = Path.Combine(root, "settings.json");
            True(AppSettingsStore.Load(path) == AppSettings.Default, "missing file returns defaults");

            var settings = new AppSettings(300, 700, 2500);
            True(AppSettingsStore.TrySave(settings, path), "save succeeds");
            True(File.Exists(path), "settings file written");

            AppSettings loaded = AppSettingsStore.Load(path);
            Equal(300, loaded.ProcessIntervalMs, "process interval round-trips");
            Equal(700, loaded.NetworkIntervalMs, "network interval round-trips");
            Equal(2500, loaded.PerformanceIntervalMs, "performance interval round-trips");

            // 损坏与版本不符都回落默认值，不抛异常。
            File.WriteAllText(path, "{ not json");
            True(AppSettingsStore.Load(path) == AppSettings.Default, "malformed file falls back to defaults");

            File.WriteAllText(path, "{\"version\":99,\"processIntervalMs\":300}");
            True(AppSettingsStore.Load(path) == AppSettings.Default, "bad version falls back to defaults");

            File.WriteAllText(path, "{\"version\":1,\"processIntervalMs\":0,\"networkIntervalMs\":50,\"performanceIntervalMs\":999999}");
            AppSettings normalized = AppSettingsStore.Load(path);
            Equal(AppSettings.DefaultProcessIntervalMs, normalized.ProcessIntervalMs, "zero field normalized on load");
            Equal(AppSettings.MinIntervalMs, normalized.NetworkIntervalMs, "low field normalized on load");
            Equal(AppSettings.MaxIntervalMs, normalized.PerformanceIntervalMs, "high field normalized on load");
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    private static void PollingRateFormatting()
    {
        EqualText("1Hz", PollingRate.FormatHz(1000), "1000ms is 1Hz");
        EqualText("2Hz", PollingRate.FormatHz(500), "500ms is 2Hz");
        EqualText("2.5Hz", PollingRate.FormatHz(400), "400ms is 2.5Hz");
        EqualText("1s", PollingRate.FormatSeconds(1000), "1000ms is 1s");
        EqualText("0.5s", PollingRate.FormatSeconds(500), "500ms is 0.5s");
        EqualText("60 秒", PollingRate.FormatDuration(60_000), "60s window label");
        EqualText("6 秒", PollingRate.FormatDuration(6_000), "6s window label");
    }

    private static void ApplySettingsUpdatesRuntimeVms()
    {
        string root = NewTempRoot();
        try
        {
            string path = Path.Combine(root, "settings.json");
            var vm = new MainViewModel(useRealData: true, stats: false, probeExit: false, settingsPath: path);

            try
            {
                Equal(1000, vm.Settings.ProcessIntervalMs, "initial vm setting process");
                NetworkViewModel network = vm.NetworkVM;
                Equal(500, network.PollIntervalMs, "initial network poll interval");
                PerformanceViewModel performance = vm.PerformanceVM;
                Equal(1000, performance.IntervalMs, "initial performance interval");

                var updated = new AppSettings(400, 800, 2000);
                True(vm.ApplySettings(updated), "apply settings saved");

                Equal(400, vm.Settings.ProcessIntervalMs, "vm setting process updated");
                Equal(800, network.PollIntervalMs, "network vm poll interval updated");
                Equal(800, vm.NetworkVM.PollIntervalMs, "network setting reflected on vm");
                Equal(2000, performance.IntervalMs, "performance vm interval updated through settings");
                True(vm.ModeText.Contains("2.5Hz", StringComparison.Ordinal), "mode text reflects new process rate");

                AppSettings persisted = AppSettingsStore.Load(path);
                Equal(400, persisted.ProcessIntervalMs, "persisted process interval");
                Equal(800, persisted.NetworkIntervalMs, "persisted network interval");
                Equal(2000, persisted.PerformanceIntervalMs, "persisted performance interval");

                // 重复应用同一份设置：仍写入文件，且 VM 状态不变。
                True(vm.ApplySettings(updated), "same settings still saved");
                Equal(2000, performance.IntervalMs, "unchanged settings keep performance interval");
            }
            finally
            {
                vm.Dispose();
            }
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    private static void RuntimeIntervalSettersClamp()
    {
        var collector = new ProcessCollector(tickMs: 500);
        try
        {
            Equal(500, collector.IntervalMs, "collector keeps valid interval");
            collector.SetInterval(2500);
            Equal(2500, collector.IntervalMs, "collector updates interval");
            collector.SetInterval(50);
            Equal(AppSettings.MinIntervalMs, collector.IntervalMs, "collector clamps below minimum");
            collector.SetInterval(99_999);
            Equal(AppSettings.MaxIntervalMs, collector.IntervalMs, "collector clamps above maximum");
        }
        finally
        {
            collector.Dispose();
        }

        var session = new MetricsSession(
            () => default,
            _ => { },
            () => { },
            tickMs: 500);
        Equal(500, session.TickMs, "metrics session keeps valid interval");
        session.SetInterval(2000);
        Equal(2000, session.TickMs, "metrics session updates interval");
        session.SetInterval(50);
        Equal(AppSettings.MinIntervalMs, session.TickMs, "metrics session clamps below minimum");
        session.SetInterval(99_999);
        Equal(AppSettings.MaxIntervalMs, session.TickMs, "metrics session clamps above maximum");

        var perf = new PerformanceViewModel(System.Windows.Threading.Dispatcher.CurrentDispatcher, 5000);
        try
        {
            Equal(5000, perf.IntervalMs, "performance vm keeps valid interval");
            EqualText("占用率 · 300 秒", perf.WindowLabel, "performance window label matches constructor interval");
            perf.SetInterval(2000);
            Equal(2000, perf.IntervalMs, "performance vm updates interval");
            EqualText("占用率 · 120 秒", perf.WindowLabel, "performance window label follows interval");
            perf.SetInterval(50);
            Equal(AppSettings.MinIntervalMs, perf.IntervalMs, "performance vm clamps below minimum");
        }
        finally
        {
            perf.Dispose();
        }
    }

    private static void PortOwnerCacheHandlesConcurrentResolve()
    {
        PortEntry[] entries =
        {
            PortEntryOf("TCP4", "0.0.0.0:80", "1.1.1.1:1000", "ESTABLISHED", 10, 80, 1000),
            PortEntryOf("UDP4", "0.0.0.0:5353", "—", "—", 11, 5353, 0)
        };
        var cache = new PortOwnerIdentityCache(8);

        Task[] tasks = Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            for (int i = 0; i < 100; i++)
            {
                Dictionary<uint, string> resolved = PortOwnerIdentity.ResolveCurrent(
                    entries,
                    cache,
                    static (uint pid, out long createTime) =>
                    {
                        createTime = pid == 10 ? 500 : 600;
                        return true;
                    },
                    static (uint pid, out ProcessIdentitySample identity) =>
                    {
                        identity = new ProcessIdentitySample(
                            pid == 10 ? 500 : 600,
                            pid == 10 ? "a.exe" : "b.exe");
                        return true;
                    },
                    out _, out _, out _, out _);

                True(resolved.Count == 2, "concurrent resolve returns both owners");
                EqualText("a.exe", resolved[10], "concurrent owner 10 name");
                EqualText("b.exe", resolved[11], "concurrent owner 11 name");
            }
        })).ToArray();

        Task.WaitAll(tasks);
        Equal(2, cache.Count, "concurrent resolve keeps bounded cache entries");
    }
}
