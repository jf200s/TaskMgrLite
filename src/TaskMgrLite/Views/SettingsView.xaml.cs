using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using TaskMgrLite.Core;
using TaskMgrLite.ViewModels;

namespace TaskMgrLite.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// “安装驱动”：只释放/跳转官方签名安装器，绝不在本进程里做任何驱动安装操作。
    /// 目前跳转到 PawnIO 下载页；后续如果要随包携带官方签名安装器，
    /// 在这里改成启动已释放到临时目录的 exe，同样需要用户在 UAC 提示上手动确认。
    /// </summary>
    private void OnInstallDriverClick(object sender, RoutedEventArgs e)
    {
        OpenUrl(SettingsViewModel.PawnIoDownloadUrl);
    }

    private void OnPawnIoLinkClick(object sender, RoutedEventArgs e)
    {
        OpenUrl(SettingsViewModel.PawnIoDownloadUrl);
        e.Handled = true;
    }

    /// <summary>
    /// "以管理员身份重启"：本控件不知道怎么拉起提权重启（那需要 MainViewModel 的
    /// UiState 快照），只把点击转发给 VM 的事件，由 MainWindow 订阅后处理——
    /// MainWindow 已经有一条现成的提权重启路径（OnToastElevateClick），这里复用它，
    /// 不新开第二套 ElevationHelper 调用方式。
    /// </summary>
    private void OnElevateClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
            vm.RequestElevatedRestart();
    }

    private void OnIntervalSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        if (IntervalCombo.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        if (!int.TryParse(tag, out int ms)) return;

        vm.SensorIntervalMs = ms;
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            // 跳转失败（例如没有默认浏览器）不应该影响主程序；记日志即可。
            Log.WriteLine("[settings] 打开驱动下载页失败 " + ex);
        }
    }
}
