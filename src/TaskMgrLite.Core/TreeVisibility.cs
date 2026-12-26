namespace TaskMgrLite.Core;

/// <summary>
/// 树的可见性状态：折叠集合、当前有子节点的父集合，以及由扁平化得到的可见行序列。
///
/// 只做“节点表 + 折叠 + 模式 + 排序 + 搜索 → 可见行”的纯计算，不接触 WPF 集合和视图；
/// 把可见行同步到 Rows、恢复选中仍是 MainViewModel 的胶水。
/// 叶子剪枝用缓存的委托，避免每帧分配闭包。
/// </summary>
public sealed class TreeVisibility
{
    private readonly List<FlatNode> _desired = new(1024);
    private readonly List<ProcKey> _desiredKeys = new(1024);
    private readonly HashSet<ProcKey> _collapsed = new(256);
    private readonly HashSet<ProcKey> _parentsWithChildren = new(256);
    private readonly Predicate<ProcKey> _hasNoChildren;

    public TreeVisibility()
    {
        _hasNoChildren = key => !_parentsWithChildren.Contains(key);
    }

    public List<FlatNode> Desired => _desired;

    /// <summary>可见行的 key 序列，与 Desired 等长；VisibleListSync 直接消费它。</summary>
    public List<ProcKey> DesiredKeys => _desiredKeys;

    /// <summary>被显式折叠的 key。默认展开，所以集合只会随用户操作增长。</summary>
    public HashSet<ProcKey> Collapsed => _collapsed;

    /// <summary>展平顺手填好的“当前有合法子节点”的集合；折叠切换用它挡住旧行。</summary>
    public HashSet<ProcKey> ParentsWithChildren => _parentsWithChildren;

    public bool HasChildren(ProcKey key) => _parentsWithChildren.Contains(key);

    /// <summary>
    /// 重建可见行：树形走展平（可选同级排序 / 搜索过滤），平铺按节点顺序全部可见。
    ///
    /// 树形展平会顺便填 <see cref="ParentsWithChildren"/>，随后释放“没有子节点”的折叠 key：
    /// 叶子没有子行可藏，释放只保证之后有新子进程出生时按默认展开处理。
    /// 搜索生效时不做叶子剪枝：子进程只是被过滤掉，并没有退出，折叠状态要留到搜索清空后。
    ///
    /// <paramref name="flattener"/> 由调用方持有并复用（杀进程树也要用它建索引）。
    /// </summary>
    public void Rebuild(
        TreeFlattener flattener,
        NodeRef[] nodes,
        int count,
        ProcessViewMode mode,
        in SortState sort,
        NodeOrderValues[]? values,
        string? appliedSearch,
        string?[]? filterDescriptions = null)
    {
        _desired.Clear();

        if (mode == ProcessViewMode.Tree)
        {
            // 同级按当前列排序（没选列时按名称、PID）；搜索生效时只由匹配的行建树。
            flattener.Flatten(
                nodes,
                count,
                _collapsed,
                _desired,
                _parentsWithChildren,
                new TreeOrderOptions(sort, values, appliedSearch, filterDescriptions));

            if (string.IsNullOrWhiteSpace(appliedSearch))
                CollapseState.Prune(_collapsed, _hasNoChildren);
        }
        else
        {
            for (int i = 0; i < count; i++)
                _desired.Add(new FlatNode(nodes[i].Key, 0, false));
        }

        _desiredKeys.Clear();
        for (int i = 0; i < _desired.Count; i++)
            _desiredKeys.Add(_desired[i].Key);
    }
}
