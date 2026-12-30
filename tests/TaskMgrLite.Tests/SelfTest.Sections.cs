using TaskMgrLite.ViewModels;

namespace TaskMgrLite.Core;

/// <summary>
/// 顶层导航状态与启动入口的自检。MainViewModel 统一持有分区状态和性能 VM，
/// 避免出现“性能页可见但 VM 仍认为是进程页”，或提前启动与 Loaded 重复加载数据。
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

    private static void StartupDataIsIdempotent()
    {
        var vm = new MainViewModel(useRealData: false, stats: false, probeExit: false);

        try
        {
            vm.StartData();
            True(vm.Rows.Count == FakeProcessData.Total, "early startup loads fake rows once");

            vm.StartData();
            vm.Start();   // Loaded 的常规入口与提前入口重叠时必须保持幂等。
            True(vm.Rows.Count == FakeProcessData.Total, "repeated startup does not reload rows");
        }
        finally
        {
            vm.Dispose();
        }
    }
}
