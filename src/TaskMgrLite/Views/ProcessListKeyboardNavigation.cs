using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using TaskMgrLite.Core;
using TaskMgrLite.ViewModels;

namespace TaskMgrLite.Views;

/// <summary>
/// ProcessList 的扩展键盘导航：Home/End、PageUp/PageDown、首字母 type-ahead。
///
/// 只操作 ListView 的 SelectedIndex / ScrollIntoView / 容器 Focus，不直接碰
/// VirtualizingStackPanel 内部状态——ScrollIntoView 对未实例化的索引会触发
/// VirtualizingStackPanel.BringIndexIntoView，只实例化目标行本身（以及它附近
/// 按虚拟化缓存策略保留的少量行），不会把跳过的中间行全部具体化。
///
/// 纯计算（翻页目标索引、首字母匹配）在 Core/ListNavigation.cs 和
/// Core/TypeAheadMatcher.cs，可被 --selftest 直接覆盖；这里只做 WPF 接线，
/// 不重复验证那两个纯函数的边界条件。
///
/// 独立于 MainWindow 的 Left/Right 树形展开/折叠处理（那个只认 Left/Right，
/// 这里只认 Home/End/PageUp/PageDown/可打印字符），两者挂在同一个
/// PreviewKeyDown 上互不冲突。
/// </summary>
internal sealed class ProcessListKeyboardNavigation
{
    private readonly ListView _list;
    private string _typeAheadBuffer = string.Empty;
    private long _typeAheadLastMs;

    public ProcessListKeyboardNavigation(ListView list)
    {
        _list = list;
        _list.PreviewKeyDown += OnPreviewKeyDown;
        _list.PreviewTextInput += OnPreviewTextInput;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Home:
                MoveTo(0);
                e.Handled = true;
                break;

            case Key.End:
                MoveTo(_list.Items.Count - 1);
                e.Handled = true;
                break;

            case Key.PageUp:
                MoveByPage(direction: -1);
                e.Handled = true;
                break;

            case Key.PageDown:
                MoveByPage(direction: 1);
                e.Handled = true;
                break;
        }
    }

    private void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text))
            return;

        char c = e.Text[0];
        if (char.IsControl(c))
            return;

        long now = Environment.TickCount64;
        _typeAheadBuffer = TypeAheadMatcher.AppendChar(_typeAheadBuffer, c, _typeAheadLastMs, now);
        _typeAheadLastMs = now;

        // Items 是数据层（ICollectionView over Rows），只取 .Name 不会触碰可视树，
        // 不会强制实例化任何容器。
        var names = new List<string>(_list.Items.Count);
        foreach (object item in _list.Items)
        {
            if (item is ProcessRowViewModel row)
                names.Add(row.Name);
        }

        if (names.Count == 0)
            return;

        int currentIndex = _list.SelectedIndex;
        int? match = TypeAheadMatcher.FindMatch(names, currentIndex, _typeAheadBuffer);

        if (match is int index)
        {
            MoveTo(index);
            e.Handled = true;
        }
    }

    private void MoveByPage(int direction)
    {
        int count = _list.Items.Count;
        if (count == 0)
            return;

        int current = _list.SelectedIndex >= 0 ? _list.SelectedIndex : 0;
        int pageSize = ComputePageSize();
        int target = ListNavigation.PageIndex(current, count, pageSize, direction);
        MoveTo(target);
    }

    private int ComputePageSize()
    {
        ScrollViewer? scroll = MainWindow.FindScrollViewer(_list);
        double viewport = scroll?.ViewportHeight ?? 0;
        return ListNavigation.ComputePageSize(viewport, EstimateRowHeight());
    }

    /// <summary>
    /// 用已实例化容器的真实 ActualHeight；虚拟化下大多数行此刻并未实例化，
    /// 只要找到任意一个已实例化的就够了，不需要也不应该为了测量去强制生成更多容器。
    /// 一行都没实例化时（刚打开、还没来得及出第一帧）退回 ListNavigation 的估算值。
    /// </summary>
    private double EstimateRowHeight()
    {
        if (_list.ItemContainerGenerator.Status != GeneratorStatus.ContainersGenerated)
            return 0;

        for (int i = 0; i < _list.Items.Count; i++)
        {
            if (_list.ItemContainerGenerator.ContainerFromIndex(i) is ListViewItem { ActualHeight: > 0 } container)
                return container.ActualHeight;
        }

        return 0;
    }

    private void MoveTo(int index)
    {
        if (index < 0 || index >= _list.Items.Count)
            return;

        _list.SelectedIndex = index;

        object item = _list.Items[index];
        _list.ScrollIntoView(item);

        // ScrollIntoView 触发的容器生成不一定在这一帧同步完成；延到下一次布局
        // 再抓它来给键盘焦点——和 MainWindow.OnFilterApplied 的滚动修复用的是
        // 同一种节流方式（Dispatcher.BeginInvoke(Loaded, ...)）。
        _list.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (_list.ItemContainerGenerator.ContainerFromItem(item) is ListViewItem container)
                container.Focus();
        }));
    }
}
