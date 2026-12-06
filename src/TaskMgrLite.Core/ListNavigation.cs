namespace TaskMgrLite.Core;

/// <summary>
/// 列表键盘导航的纯计算：PageUp/PageDown 的目标索引、视口可容纳的行数估算。
/// 不碰任何 WPF 类型，可被 --selftest 直接覆盖。真正的 ScrollIntoView / 容器
/// 虚拟化接线在 Views/ProcessListKeyboardNavigation.cs。
/// </summary>
public static class ListNavigation
{
    // 回退行高：仅当还没有任何容器被实例化、拿不到真实 ActualHeight 时使用，
    // 数值取自 Themes/Dark.xaml 里 ListViewItem 的 MinHeight，只是一个合理估算，
    // 不是必须保持一致的强约束——实际行高永远以已实例化容器的 ActualHeight 为准。
    internal const double DefaultRowHeight = 24.0;

    /// <summary>
    /// 视口能完整容纳的行数。至少返回 1，避免视口过小或行高异常时
    /// PageUp/PageDown 算出 0 行导致按键看起来毫无反应。
    /// </summary>
    public static int ComputePageSize(double viewportHeight, double rowHeight)
    {
        if (rowHeight <= 0)
            rowHeight = DefaultRowHeight;

        if (viewportHeight <= 0)
            return 1;

        int rows = (int)(viewportHeight / rowHeight);
        return Math.Max(1, rows);
    }

    /// <summary>
    /// PageUp（direction=-1）/ PageDown（direction=+1）的目标索引，
    /// 按 pageSize 整页移动，越界夹到 [0, count-1]；列表为空时返回 -1。
    /// </summary>
    public static int PageIndex(int currentIndex, int count, int pageSize, int direction)
    {
        if (count <= 0)
            return -1;

        if (pageSize < 1)
            pageSize = 1;

        int target = currentIndex + direction * pageSize;
        return Math.Clamp(target, 0, count - 1);
    }
}
