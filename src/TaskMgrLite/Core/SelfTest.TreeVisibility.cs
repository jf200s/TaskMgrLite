namespace TaskMgrLite.Core;

/// <summary>
/// 视图层纯逻辑（TreeVisibility）的用例：树/平铺重建、叶子剪枝、搜索期间的折叠保留。
/// </summary>
public static partial class SelfTest
{
    private static void TreeVisibilityRebuildsTreeAndFlat()
    {
        NodeRef[] nodes = Nodes((1, 0), (2, 1), (3, 1), (4, 2));
        var visibility = new TreeVisibility();
        var flattener = new TreeFlattener();

        visibility.Rebuild(
            flattener,
            nodes,
            nodes.Length,
            ProcessViewMode.Tree,
            SortState.Empty,
            values: null,
            appliedSearch: null);

        Equal(4, visibility.Desired.Count, "tree row count");
        Equal(4, visibility.DesiredKeys.Count, "keys aligned with rows");
        Equal(2, visibility.Desired[2].Depth, "grandchild depth in pre-order");
        True(visibility.HasChildren(new ProcKey(1, 1)), "root tracked as parent");
        True(!visibility.HasChildren(new ProcKey(4, 1)), "leaf is not a parent");

        visibility.Rebuild(
            flattener,
            nodes,
            nodes.Length,
            ProcessViewMode.Flat,
            SortState.Empty,
            values: null,
            appliedSearch: null);

        Equal(4, visibility.Desired.Count, "flat row count");
        Equal(0, visibility.Desired[3].Depth, "flat depth is zero");
        True(!visibility.Desired[3].HasChildren, "flat hides child state");
        Equal(4, visibility.DesiredKeys.Count, "flat keys aligned");
    }

    private static void TreeVisibilityPrunesLeafCollapse()
    {
        var visibility = new TreeVisibility();
        var flattener = new TreeFlattener();
        var parent = new ProcKey(1, 1);
        visibility.Collapsed.Add(parent);

        NodeRef[] withChild = Nodes((1, 0), (2, 1));
        visibility.Rebuild(
            flattener,
            withChild,
            withChild.Length,
            ProcessViewMode.Tree,
            SortState.Empty,
            null,
            null);

        True(visibility.Collapsed.Contains(parent), "collapse kept while child exists");
        Equal(1, visibility.Desired.Count, "collapsed hides the child");

        // 最后一个子进程退出：展平后该 key 不再是父节点，折叠状态必须释放。
        NodeRef[] withoutChild = Nodes((1, 0));
        visibility.Rebuild(
            flattener,
            withoutChild,
            withoutChild.Length,
            ProcessViewMode.Tree,
            SortState.Empty,
            null,
            null);

        True(!visibility.Collapsed.Contains(parent), "leaf collapse released");
    }

    private static void TreeVisibilityKeepsCollapseWhileFiltering()
    {
        var visibility = new TreeVisibility();
        var flattener = new TreeFlattener();
        var parent = new ProcKey(1, 1);
        visibility.Collapsed.Add(parent);

        NodeRef[] nodes = Nodes((1, 0), (2, 1));
        var values = new[]
        {
            new NodeOrderValues("parent.exe", 0, 0, 0),
            new NodeOrderValues("child.exe", 0, 0, 0)
        };

        // 搜索生效时子进程只是被过滤掉，不能把折叠状态当成“叶子”释放。
        visibility.Rebuild(
            flattener,
            nodes,
            nodes.Length,
            ProcessViewMode.Tree,
            SortState.Empty,
            values,
            "child");

        ExpectPids(new uint[] { 2 }, visibility.Desired, "filtered to matching child");
        Equal(0, visibility.Desired[0].Depth, "unmatched parent is not visible");
        True(visibility.Collapsed.Contains(parent), "collapse survives filtering");
    }
}
