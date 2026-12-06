namespace TaskMgrLite.Core;

/// <summary>
/// 折叠时的选中迁移判断。展平结果是前序：祖先之后、深度仍大于祖先的连续行
/// 就是它的子树。只在用户折叠时调用，O(n)，不进入 1Hz 热路径。
/// </summary>
public static class TreeSelection
{
    public static bool ShouldMoveSelection(
        IReadOnlyList<FlatNode> flat,
        ProcKey collapsed,
        ProcKey? selected)
    {
        if (selected is not ProcKey candidateKey)
            return false;

        int ancestor = IndexOf(flat, collapsed);
        if (ancestor < 0)
            return false;

        int candidate = IndexOf(flat, candidateKey);
        if (candidate <= ancestor)
            return false;

        int depth = flat[ancestor].Depth;
        for (int i = ancestor + 1; i <= candidate; i++)
        {
            if (flat[i].Depth <= depth)
                return false;
        }

        return true;
    }

    private static int IndexOf(IReadOnlyList<FlatNode> flat, ProcKey key)
    {
        for (int i = 0; i < flat.Count; i++)
        {
            if (flat[i].Key.Equals(key))
                return i;
        }

        return -1;
    }
}
