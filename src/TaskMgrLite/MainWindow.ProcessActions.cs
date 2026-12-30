using System.Windows;
using TaskMgrLite.Core;
using TaskMgrLite.ViewModels;

namespace TaskMgrLite;

public partial class MainWindow
{
    // ---------------- Round 3：结束进程 / 命令行懒加载 ----------------

    private async void OnKillProcessClick(object sender, RoutedEventArgs e)
    {
        await KillSelectedAsync(tree: false);
    }

    private async void OnKillTreeClick(object sender, RoutedEventArgs e)
    {
        await KillSelectedAsync(tree: true);
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.RequestRefresh();
    }

    private async void OnOpenLocationClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        if (ProcessList.SelectedItem is not ProcessRowViewModel row) return;

        try
        {
            ProcessDetailsResult details = await vm.GetDetailsAsync(row);

            if (string.IsNullOrEmpty(details.ImagePath))
            {
                ShowToast($"无法读取进程路径：{details.PathDisplay}", details.HasAccessDenied);
                return;
            }

            if (!ExplorerLauncher.TryOpen(details.ImagePath, out string error))
                ShowToast("无法打开文件所在位置：" + error, details.HasAccessDenied);
        }
        catch (Exception ex)
        {
            ShowToast("打开文件所在位置失败：" + ex.Message, canElevate: false);
        }
    }

    private void OnCopyPidClick(object sender, RoutedEventArgs e)
    {
        if (ProcessList.SelectedItem is not ProcessRowViewModel row) return;

        try
        {
            Clipboard.SetText(row.Pid.ToString());
            ShowToast($"已复制 PID {row.Pid}");
        }
        catch (Exception ex)
        {
            ShowToast("复制 PID 失败：" + ex.Message);
        }
    }

    private async void OnCopyPathClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        if (ProcessList.SelectedItem is not ProcessRowViewModel row) return;

        try
        {
            ProcessDetailsResult details = await vm.GetDetailsAsync(row);

            if (string.IsNullOrEmpty(details.ImagePath))
            {
                ShowToast($"无法复制路径：{details.PathDisplay}", details.HasAccessDenied);
                return;
            }

            Clipboard.SetText(details.ImagePath);
            ShowToast("已复制进程路径");
        }
        catch (Exception ex)
        {
            ShowToast("复制路径失败：" + ex.Message);
        }
    }

    private async Task KillSelectedAsync(bool tree)
    {
        if (DataContext is not MainViewModel vm) return;

        if (ProcessList.SelectedItem is not ProcessRowViewModel row)
        {
            MessageBox.Show(this, "请先选择一个进程。", "结束进程",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            KillReport report = await vm.KillAsync(row, tree);
            string label = tree
                ? $"结束进程树（{row.Name}）"
                : $"结束进程（{row.Name}）";

            ShowKillToast(report, label);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "结束进程失败：" + ex.Message, "结束进程",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ShowKillToast(KillReport report, string label)
    {
        _lastKillReport = report;
        _lastKillLabel = label;

        // 已经是管理员权限时再提权重启不会改变结果（PPL/系统保护的拒绝访问与普通权限
        // 不足是同一个 Win32 错误码），不弹按钮，避免无效重启循环。
        bool offerElevate = report.HasAccessDenied && !ElevationHelper.IsCurrentProcessElevated();

        ToastText.Text = report.BuildSummary(label) +
            (report.HasAccessDenied && !offerElevate ? "（已是管理员权限，可能是系统保护进程）" : "");
        ToastDetailsButton.Visibility = report.HasFailures ? Visibility.Visible : Visibility.Collapsed;
        ToastElevateButton.Visibility = offerElevate ? Visibility.Visible : Visibility.Collapsed;
        ToastActions.Visibility =
            report.HasFailures || offerElevate ? Visibility.Visible : Visibility.Collapsed;

        Toast.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void ShowToast(string message) => ShowToast(message, canElevate: false);

    private void ShowToast(string message, bool canElevate)
    {
        _lastKillReport = null;
        _lastKillLabel = string.Empty;

        ToastText.Text = message;
        ToastDetailsButton.Visibility = Visibility.Collapsed;
        ToastElevateButton.Visibility = canElevate ? Visibility.Visible : Visibility.Collapsed;
        ToastActions.Visibility = canElevate ? Visibility.Visible : Visibility.Collapsed;

        Toast.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void HideToast()
    {
        _toastTimer.Stop();
        Toast.Visibility = Visibility.Collapsed;
    }

    private void OnToastCloseClick(object sender, RoutedEventArgs e) => HideToast();

    private void OnToastDetailsClick(object sender, RoutedEventArgs e)
    {
        if (_lastKillReport is not KillReport report) return;

        HideToast();
        MessageBox.Show(
            this,
            report.BuildMessage(_lastKillLabel),
            "结束进程详情",
            MessageBoxButton.OK,
            report.HasFailures ? MessageBoxImage.Warning : MessageBoxImage.Information);
    }

    private void OnToastElevateClick(object sender, RoutedEventArgs e)
    {
        HideToast();

        UiState? state = (DataContext as MainViewModel)?.CaptureUiState();
        if (!ElevationHelper.TryRestartElevated(state))
        {
            ShowToast("提权启动被取消或失败。");
            return;
        }

        // 提权进程已拉起：退出当前实例由 UI 侧负责，ElevationHelper 不再依赖 Application。
        Application.Current.Shutdown();
    }
}
