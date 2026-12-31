using System.Windows;
using System.Windows.Controls;
using TaskMgrLite.ViewModels;
using TaskMgrLite.Views;

namespace TaskMgrLite;

public partial class MainWindow
{
    private NetworkView? _networkView;
    private PerformanceView? _performanceViewControl;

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
        ProcessHost.Visibility = Visibility.Visible;
        NetworkHost.Visibility = Visibility.Collapsed;
        PerformanceHost.Visibility = Visibility.Collapsed;

        vm.ShowProcessesCommand.Execute(null);
    }

    private void ShowNetworkSection(MainViewModel vm)
    {
        if (_networkView is null)
        {
            _networkView = new NetworkView { DataContext = vm.NetworkVM };
            NetworkHost.Children.Add(_networkView);
        }

        ProcessHost.Visibility = Visibility.Collapsed;
        NetworkHost.Visibility = Visibility.Visible;
        PerformanceHost.Visibility = Visibility.Collapsed;

        vm.ShowNetworkCommand.Execute(null);
    }

    private void ShowPerformanceSection(MainViewModel vm)
    {
        // 分区状态和性能页生命周期（激活 / 假数据闩锁）都在 MainViewModel；
        // 视图本身也延迟到首次进入时创建，避免启动时初始化整套图表。
        vm.ShowPerformanceCommand.Execute(null);

        ProcessHost.Visibility = Visibility.Collapsed;
        NetworkHost.Visibility = Visibility.Collapsed;

        if (_performanceViewControl is null)
        {
            _performanceViewControl = new PerformanceView { DataContext = vm.PerformanceVM };
            PerformanceHost.Children.Add(_performanceViewControl);
        }
        else if (!ReferenceEquals(_performanceViewControl.DataContext, vm.PerformanceVM))
        {
            _performanceViewControl.DataContext = vm.PerformanceVM;
        }

        PerformanceHost.Visibility = Visibility.Visible;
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

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        var dialog = new SettingsWindow(vm.Settings) { Owner = this };
        if (dialog.ShowDialog() != true)
            return;

        bool saved = vm.ApplySettings(dialog.Result);
        ShowToast(saved
            ? "设置已保存并立即生效。"
            : "设置已应用，但写入设置文件失败（下次启动可能不保留）。");
    }
}
