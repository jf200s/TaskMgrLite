using System.Windows;
using System.Windows.Controls;
using TaskMgrLite.ViewModels;

namespace TaskMgrLite;

public partial class MainWindow
{
    /// <summary>
    /// 三个顶层视图共用同一组 RadioButton。Checked 是唯一入口，鼠标、键盘和 UIA
    /// 的 SelectionItemPattern 都会走到这里。
    /// </summary>
    private void OnNavChecked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string section })
            return;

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

        vm.ShowProcessesCommand.Execute(null);
    }

    private void ShowNetworkSection(MainViewModel vm)
    {
        _performance?.Deactivate();

        ProcessHost.Visibility = Visibility.Collapsed;
        NetworkHost.Visibility = Visibility.Visible;
        PerformanceHost.Visibility = Visibility.Collapsed;

        vm.ShowNetworkCommand.Execute(null);
    }

    private void ShowPerformanceSection(MainViewModel vm)
    {
        // 停掉 2Hz 端口轮询，并让 VM 的当前分区与实际可见分区保持一致。
        vm.ShowPerformanceCommand.Execute(null);

        _performance ??= new PerformanceViewModel(Dispatcher);
        PerformanceViewControl.DataContext = _performance;

        if (!vm.UseRealData)
            _performance.ShowUnavailable("假数据模式不读取真实性能数据");

        ProcessHost.Visibility = Visibility.Collapsed;
        NetworkHost.Visibility = Visibility.Collapsed;
        PerformanceHost.Visibility = Visibility.Visible;

        // PerformanceView 的 IsVisibleChanged 也会兜底 Activate。这里显式调用保证
        // 即使以后把视图换掉，线程生命周期仍由导航驱动。
        if (vm.UseRealData)
            _performance.Activate();
    }

    private void OnExpanderClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ProcessRowViewModel row }
            && DataContext is MainViewModel vm)
        {
            vm.ToggleExpanded(row);
        }

        e.Handled = true;
    }

    private void OnModeClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        if (vm.IsTreeMode) vm.SetFlatMode();
        else vm.SetTreeMode();
    }
}
