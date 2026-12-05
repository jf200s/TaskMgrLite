using System.ComponentModel;

namespace TaskMgrLite.Core;

/// <summary>
/// 状态栏文案。纯格式化，不持有状态：树形和平铺的计数口径不同，
/// 集中在这里，MainViewModel 只负责在状态变化时读一次。
/// </summary>
public static class ProcessStatusText
{
    /// <summary>树形：Rows 已经只含可见行，折叠数单独给出。</summary>
    public static string Tree(int visibleRows, int total, int collapsed, in SortState sort) =>
        $"树形 · 可见 {visibleRows} / 共 {total} · 折叠 {collapsed}" + DescribeSort(sort);

    /// <summary>平铺：搜索生效时行集合仍是全量，计数要写成“可见 / 总数”。</summary>
    public static string Flat(int visibleCount, int total, bool searching, in SortState sort) =>
        $"平铺 · {(searching ? $"{visibleCount} / {total}" : $"{total}")} 条" + DescribeSort(sort);

    /// <summary>当前生效的排序；没选列时为空串。两种模式下排序都生效：平铺由视图排，树形只排同级。</summary>
    public static string DescribeSort(in SortState sort) =>
        !sort.HasSort
            ? string.Empty
            : $" · 按 {SortState.ColumnName(sort.Key!)} {(sort.Direction == ListSortDirection.Ascending ? "升序" : "降序")}";
}
