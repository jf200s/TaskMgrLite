using System.Windows;
using System.Windows.Controls;

namespace TaskMgrLite.Views;

/// <summary>
/// 左侧导航栏。只负责把选中的分区名抛给宿主窗口；分区切换和视图生命周期
/// 仍由 <see cref="MainWindow"/> 统一管理，导航控件本身不持有任何视图或 ViewModel。
/// </summary>
public partial class NavRail : UserControl
{
    /// <summary>选中分区变化；参数是 RadioButton 的 Tag（Processes / Network / Performance / Settings）。</summary>
    public event Action<string>? SectionChanged;

    public NavRail()
    {
        InitializeComponent();
    }

    private void OnChecked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string section })
            SectionChanged?.Invoke(section);
    }
}
