using System.Windows;
using TaskMgrLite.Core;
using TaskMgrLite.Interop;
using TaskMgrLite.ViewModels;

namespace TaskMgrLite;

/// <summary>
/// 左侧导航的分区切换与各分区生命周期。和 MainWindow 的命名控件、_performance/_settings
/// 字段强耦合，无法独立成类型，因此按 CODE_STANDARDS 的 Type.Part.cs 规则拆分；
/// 主文件只保留进程视图的交互接线。
/// </summary>
public partial class MainWindow : Window
{
    /// <summary>
    /// 四个顶层视图共用 NavRail。分区切换是唯一入口：鼠标、键盘和 UIA 的
    /// SelectionItemPattern 最终都会走到 NavRail 的 Checked 事件。
    /// </summary>
    private void OnNavSectionChanged(string section)
    {
        if (DataContext is not MainViewModel vm)
            return;

        switch (section)
        {
            case "Network":
                ShowNetworkSection(vm);
                break;
            case "Performance":
                ShowPerformanceSection(vm);
                break;
            case "Settings":
                ShowSettingsSection(vm);
                break;
            default:
                ShowProcessSection(vm);
                break;
        }
    }

    private void ShowProcessSection(MainViewModel vm)
    {
        _performance?.Deactivate();

        ProcessHost.Visibility = Visibility.Visible;
        NetworkHost.Visibility = Visibility.Collapsed;
        PerformanceHost.Visibility = Visibility.Collapsed;
        SettingsHost.Visibility = Visibility.Collapsed;

        vm.ShowProcessesCommand.Execute(null);
    }

    private void ShowNetworkSection(MainViewModel vm)
    {
        _performance?.Deactivate();

        ProcessHost.Visibility = Visibility.Collapsed;
        NetworkHost.Visibility = Visibility.Visible;
        PerformanceHost.Visibility = Visibility.Collapsed;
        SettingsHost.Visibility = Visibility.Collapsed;

        vm.ShowNetworkCommand.Execute(null);
    }

    private void ShowPerformanceSection(MainViewModel vm)
    {
        // 停掉 2Hz 端口轮询；MainViewModel 回到 Processes，避免它继续为端口视图重建名称映射。
        vm.ShowProcessesCommand.Execute(null);

        // 共享 _settings 常驻的 CpuSensorViewModel 实例，而不是让性能页自己造一份：
        // 温度/功耗的开关和生命周期只能由设置页驱动。
        _performance ??= new PerformanceViewModel(Dispatcher, _settings?.Sensor);
        PerformanceViewControl.DataContext = _performance;

        if (!vm.UseRealData)
            _performance.ShowUnavailable("假数据模式不读取真实性能数据");

        ProcessHost.Visibility = Visibility.Collapsed;
        NetworkHost.Visibility = Visibility.Collapsed;
        PerformanceHost.Visibility = Visibility.Visible;
        SettingsHost.Visibility = Visibility.Collapsed;

        // PerformanceView 的 IsVisibleChanged 也会兜底 Activate；这里显式调用保证
        // 即使以后把视图换掉，线程生命周期仍由导航驱动。
        if (vm.UseRealData)
            _performance.Activate();
    }

    private void ShowSettingsSection(MainViewModel vm)
    {
        // 设置页不消费真实数据，但停掉性能页的 1Hz 图表线程；CPU 传感器服务的生命周期
        // 完全由本页的开关驱动，不受"性能页当前是否可见"影响，这里不碰它。
        _performance?.Deactivate();
        vm.ShowProcessesCommand.Execute(null);

        SettingsViewControl.DataContext = _settings;

        ProcessHost.Visibility = Visibility.Collapsed;
        NetworkHost.Visibility = Visibility.Collapsed;
        PerformanceHost.Visibility = Visibility.Collapsed;
        SettingsHost.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// 设置页"以管理员身份重启"按钮的落地：和结束进程 Toast 的提权重启走同一条路径
    /// （捕获 UiState → TryRestartElevated → Shutdown）。唯一的区别是失败时的提示
    /// 方式——设置页没有现成的 Toast 上下文绑定，直接复用已有的 ShowToast 即可，
    /// 两个入口共享同一个 Toast 控件。
    /// </summary>
    private void OnSettingsElevateRequested()
    {
        UiState? state = (DataContext as MainViewModel)?.CaptureUiState();
        if (!ElevationHelper.TryRestartElevated(state))
        {
            ShowToast("提权启动被取消或失败。");
            return;
        }

        Application.Current.Shutdown();
    }
}
