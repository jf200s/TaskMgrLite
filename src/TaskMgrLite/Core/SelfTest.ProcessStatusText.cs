using System.ComponentModel;

namespace TaskMgrLite.Core;

/// <summary>
/// 状态栏文案（ProcessStatusText）的用例：两种模式的计数口径和排序后缀。
/// </summary>
public static partial class SelfTest
{
    private static void StatusTextCountsAndSort()
    {
        EqualText(
            "树形 · 可见 12 / 共 40 · 折叠 3",
            ProcessStatusText.Tree(12, 40, 3, SortState.Empty),
            "tree counts");

        EqualText(
            "平铺 · 40 条",
            ProcessStatusText.Flat(40, 40, searching: false, SortState.Empty),
            "flat without search");

        EqualText(
            "平铺 · 7 / 40 条",
            ProcessStatusText.Flat(7, 40, searching: true, SortState.Empty),
            "flat while searching");

        var sort = new SortState("MemoryMb", ListSortDirection.Descending);
        EqualText(
            "树形 · 可见 12 / 共 40 · 折叠 3 · 按 内存（专用） 降序",
            ProcessStatusText.Tree(12, 40, 3, sort),
            "numeric column sort suffix");

        EqualText(
            "树形 · 可见 1 / 共 1 · 折叠 0 · 按 名称 升序",
            ProcessStatusText.Tree(1, 1, 0, new SortState("Name", ListSortDirection.Ascending)),
            "text column ascending");
    }
}
