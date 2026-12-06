using System.ComponentModel;

namespace TaskMgrLite.Core;

/// <summary>
/// 树形展平的可选规则：同级怎么排、搜索生效时哪些行进树。
///
/// 默认值（default）等于“不排序、不过滤”，展平结果与节点输入顺序一致。
/// 生产环境总是传 Values，于是没有选排序列时也按名称、PID 稳定排序。
/// </summary>
/// <param name="Sort">列排序状态。选了列就按该列排同级；没选列按名称、PID 排。</param>
/// <param name="Values">
/// 每个节点的排序取值（<see cref="NodeOrderValues"/>），按节点下标对齐，长度不小于节点数。
/// 为 null 表示不排序。
/// </param>
/// <param name="Filter">搜索词。非空时只有匹配的行进树，父进程不匹配的行升为根。</param>
public readonly record struct TreeOrderOptions(SortState Sort, NodeOrderValues[]? Values, string? Filter)
{
    /// <summary>有取值才能排序。</summary>
    public bool HasOrder => Values is not null;

    /// <summary>空白搜索等于不过滤。</summary>
    public bool IsFiltering => !string.IsNullOrWhiteSpace(Filter);
}
