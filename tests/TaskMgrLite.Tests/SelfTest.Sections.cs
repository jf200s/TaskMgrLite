using TaskMgrLite.ViewModels;

namespace TaskMgrLite.Core;

/// <summary>
/// 顶层导航状态的自检。性能视图虽然由 MainWindow 持有具体 VM，
/// 当前分区仍由 MainViewModel 维护，避免出现“性能页可见但 VM 仍认为是进程页”。
/// </summary>
public static partial class SelfTest
{
    private static void MainSectionStateTracksPerformance()
    {
        var vm = new MainViewModel(useRealData: false, stats: false, probeExit: false);

        try
        {
            True(vm.IsProcessView, "initial section is processes");
            True(!vm.IsNetworkView && !vm.IsPerformanceView, "initial section flags are exclusive");

            vm.ShowNetworkCommand.Execute(null);
            True(vm.IsNetworkView, "network command selects network section");
            True(!vm.IsProcessView && !vm.IsPerformanceView, "network flags are exclusive");

            vm.ShowPerformanceCommand.Execute(null);
            True(vm.IsPerformanceView, "performance command selects performance section");
            True(!vm.IsProcessView && !vm.IsNetworkView, "performance flags are exclusive");

            vm.ShowProcessesCommand.Execute(null);
            True(vm.IsProcessView, "process command returns to process section");
            True(!vm.IsNetworkView && !vm.IsPerformanceView, "process flags are exclusive");
        }
        finally
        {
            vm.Dispose();
        }
    }

    private static void PerformanceVmOwnedByMainViewModel()
    {
        // 假数据模式不会启动采集线程，只验证所有权与分区生命周期。
        var vm = new MainViewModel(useRealData: false, stats: false, probeExit: false);

        try
        {
            PerformanceViewModel first = vm.PerformanceVM;
            True(ReferenceEquals(first, vm.PerformanceVM), "performance vm is created once and reused");

            vm.ShowPerformanceCommand.Execute(null);
            True(vm.IsPerformanceView, "performance command selects performance section");
            True(first.StatusText.Contains("假数据模式", StringComparison.Ordinal),
                "fake mode marks performance vm unavailable");

            vm.ShowNetworkCommand.Execute(null);
            True(!vm.IsPerformanceView && vm.IsNetworkView, "network command leaves performance section");

            vm.ShowPerformanceCommand.Execute(null);
            True(ReferenceEquals(first, vm.PerformanceVM), "performance vm survives section round trip");
        }
        finally
        {
            vm.Dispose();
        }
    }
}
