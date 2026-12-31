using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using TaskMgrLite.Core;
using TaskMgrLite.ViewModels;

namespace TaskMgrLite;

public partial class MainWindow
{
    private void OnListPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        ListViewItem? item = FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject);

        if (item is not null)
        {
            item.IsSelected = true;
            ProcessList.ContextMenu = _rowMenu;
        }
        else
        {
            // 空白处 / 表头：只提供刷新
            ProcessList.ContextMenu = _blankMenu;
        }
    }

    private void OnListLoaded(object sender, RoutedEventArgs e) => QueueCommandLineScan();

    private void OnListScrollChanged(object sender, ScrollChangedEventArgs e) => QueueCommandLineScan();

    /// <summary>
    /// 树形模式的极简键盘支持：Left 折叠、Right 展开。
    /// 只有状态真的变化才 Handled，避免叶子和平铺模式吃掉默认按键。
    /// </summary>
    private void OnListPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Left or Key.Right)) return;
        if (DataContext is not MainViewModel vm || !vm.IsTreeMode) return;
        if (ProcessList.SelectedItem is not ProcessRowViewModel row) return;

        bool expand = e.Key == Key.Right;
        if (vm.SetExpanded(row, expand))
            e.Handled = true;
    }

    private void OnListSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            if (ProcessList.SelectedItem is ProcessRowViewModel row)
            {
                vm.SelectedRow = row;
                ProcessList.ContextMenu = _rowMenu;
            }
            else
            {
                vm.SelectedRow = null;
                ProcessList.ContextMenu = _blankMenu;
            }
        }

        QueueCommandLineScan();
    }

    private void OnGeneratorStatusChanged(object? sender, EventArgs e)
    {
        if (ProcessList.ItemContainerGenerator.Status == GeneratorStatus.ContainersGenerated)
        {
            ScheduleDeferredProcessColumns();
            QueueCommandLineScan();
        }
    }

    /// <summary>
    /// 把同一轮布局里的多次滚动/选中事件合并成一次扫描。
    /// 扫描只遍历已经生成的容器（虚拟化下通常 20–40 个），不会碰全量行。
    /// </summary>
    private void QueueCommandLineScan()
    {
        if (_commandLineScanQueued) return;
        _commandLineScanQueued = true;

        Dispatcher.BeginInvoke(
            DispatcherPriority.ApplicationIdle,
            new Action(() =>
            {
                _commandLineScanQueued = false;
                RequestVisibleCommandLines();
            }));
    }

    private void RequestVisibleCommandLines()
    {
        if (DataContext is not MainViewModel vm) return;

        // 只走虚拟化面板已经实际生成的容器（通常 20–40 个），不对 Items.Count
        // 的每个索引调用 ContainerFromIndex——那会是 O(N) 并可能触发容器 realize。
        foreach (ListViewItem item in EnumerateRealizedContainers(ProcessList))
        {
            if (item.IsVisible && item.DataContext is ProcessRowViewModel row)
                vm.RequestCommandLine(row);
        }

        // 选中行即使刚滚出视口，也按需求加载
        if (ProcessList.SelectedItem is ProcessRowViewModel selected)
            vm.RequestCommandLine(selected);
    }

    /// <summary>
    /// 遍历可视化树里已经实现的 ListViewItem 容器，不触碰未 realize 的索引。
    /// 与 <see cref="LogUiDiagnostics"/> 统计 realizedRows 用的是同一种做法。
    /// </summary>
    private static IEnumerable<ListViewItem> EnumerateRealizedContainers(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is ListViewItem item)
                yield return item;
            else
                foreach (ListViewItem nested in EnumerateRealizedContainers(child))
                    yield return nested;
        }
    }

    /// <summary>
    /// 首帧后打一条诊断：如果 realizedRows 接近 items，说明虚拟化没生效，
    /// 那 500+ 行的布局成本和树模式都会是灾难。
    /// </summary>
    public void LogUiDiagnostics()
    {
        int containers = 0;
        var stack = new Stack<DependencyObject>();
        stack.Push(ProcessList);

        while (stack.Count > 0)
        {
            DependencyObject node = stack.Pop();
            if (node is ListViewItem) containers++;

            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
                stack.Push(VisualTreeHelper.GetChild(node, i));
        }

        Log.WriteLine(
            $"[ui] items={ProcessList.Items.Count} realizedRows={containers} " +
            $"canContentScroll={ScrollViewer.GetCanContentScroll(ProcessList)} " +
            $"isVirtualizing={VirtualizingPanel.GetIsVirtualizing(ProcessList)} " +
            $"scrollUnit={VirtualizingPanel.GetScrollUnit(ProcessList)}");
    }

    /// <summary>
    /// 搜索过滤后必须把虚拟化列表滚回顶部。过滤把 390+ 行压成几行时，ScrollViewer
    /// 仍停在旧偏移，VirtualizingStackPanel 不会实现任何行，UIA 和用户都只看到空白。
    /// </summary>
    private void OnFilterApplied(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            ScrollViewer? scroll = FindScrollViewer(ProcessList);
            scroll?.ScrollToTop();

            if (ProcessList.Items.Count > 0)
                ProcessList.ScrollIntoView(ProcessList.Items[0]);
        }));
    }

    internal static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer viewer) return viewer;

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            ScrollViewer? found = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
            if (found is not null) return found;
        }

        return null;
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T typed) return typed;

            current = current is Visual or Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return null;
    }
}
