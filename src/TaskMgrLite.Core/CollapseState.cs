namespace TaskMgrLite.Core;

/// <summary>
/// 折叠状态维护。
///
/// 存的是“被显式折叠”的集合，而不是“展开”的集合。默认展开有三个好处：
///   - 新进程出生时天然可见，不需要往集合里写任何东西；
///   - 出生不会让集合增长，只有用户点击折叠才会；
///   - 集合大小上界 = 活着且当前有子进程的节点数，不是历史进程总数。
///
/// 每次快照后调用一次 Prune。shouldRemove 应同时覆盖两种情况：
///   1. key 已不在 alive 集合里（进程退出 / PID 复用成新 key）；
///   2. key 对应节点当前没有任何合法子节点（最后一个子进程退出）。
/// 第 2 条让“折叠”只在有东西可折叠时存在，避免幽灵状态。
/// </summary>
public static class CollapseState
{
    /// <param name="shouldRemove">必须是缓存的委托，避免每帧分配闭包。</param>
    /// <returns>被移除的 key 数，可用来判断是否需要刷新状态文本。</returns>
    public static int Prune(HashSet<ProcKey> collapsed, Predicate<ProcKey> shouldRemove)
        => collapsed.RemoveWhere(shouldRemove);

    /// <summary>
    /// 只在“当前确实有合法子节点”时接受折叠切换。
    /// 这一层用于挡住“点击落到上一帧旧行”的竞态：
    /// 进程已经退出、或最后一个子进程刚退出时，key 不在 parentsWithChildren 里，直接拒绝。
    /// </summary>
    /// <returns>true 表示状态确实翻转了；false 表示这是一次无效点击。</returns>
    public static bool Toggle(
        HashSet<ProcKey> collapsed,
        ProcKey key,
        HashSet<ProcKey> parentsWithChildren)
    {
        // 目标状态：当前已折叠 → 展开；当前已展开 → 折叠。
        return Set(collapsed, key, expand: collapsed.Contains(key), parentsWithChildren);
    }

    /// <summary>
    /// 显式设置展开状态。返回 false 表示没有变化：key 没有子节点、已经处于目标状态，
    /// 或者这是一次落在上一帧旧行上的无效操作。
    /// </summary>
    public static bool Set(
        HashSet<ProcKey> collapsed,
        ProcKey key,
        bool expand,
        HashSet<ProcKey> parentsWithChildren)
    {
        if (!parentsWithChildren.Contains(key))
            return false;

        return expand ? collapsed.Remove(key) : collapsed.Add(key);
    }
}
