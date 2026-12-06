using System.ComponentModel;

namespace TaskMgrLite.Core;

/// <summary>
/// 树形下同级顺序的记忆。
///
/// 一组同级的顺序这样决定：
///   - 排序列或方向变了：整组按列重排（相当于用户重新点了一次列头）；
///   - 组里出现新成员（新进程出生、换了父进程、折叠或过滤之后重新出现的行）：
///     已有的行保持原顺序，新成员按当前数值插进去，做法和平铺下新行的插入一致。
///     换了父进程的行即使一直可见也算新成员：它的旧位置属于旧的同级组，不能拿来排新组；
///   - 其余情况（数值每秒变化、有进程退出）：顺序原样不动。
///
/// 这样 CPU、内存这些每秒都在变的数值不会让行来回跳，和平铺一致（平铺的列排序也不是实时的，
/// 要重新点列头才重排）。稳定状态下每组只做一次“按上次位置”的排序，行不动就没有集合事件，
/// 也就没有分配。
///
/// 上一次的布局记成 key → (父 key, 位置)，根节点用“自己是自己的父节点”表示。
/// 实例由 <see cref="TreeFlattener"/> 持有；字典只 Clear 不重建，稳定状态零分配。
/// </summary>
public sealed class SiblingLayout
{
    private readonly record struct Entry(ProcKey Parent, int Position);

    private readonly Dictionary<ProcKey, Entry> _last = new(1024);
    private readonly SiblingComparer _comparer = new();

    // 展平期间按节点下标对齐的“上一次位置”；没有记录的节点是 int.MaxValue。
    private int[] _rank = new int[1024];

    // Remember 用：每个深度上最近出现过的 key，用来找一行的父节点。
    private ProcKey[] _keyAtDepth = new ProcKey[65];

    private SortState _lastSort = SortState.Empty;
    private bool _seen;
    private bool _resort;

    /// <summary>
    /// 每次展平开头调用：登记排序条件，刷新每个节点的“上一次位置”。
    /// 第一次展平，或者排序列 / 方向和上次不同时，本轮所有同级组都按列重排。
    /// </summary>
    public void Begin(NodeRef[] nodes, int count, SortState sort, NodeOrderValues[] values)
    {
        _resort = !_seen || sort != _lastSort;
        _seen = true;
        _lastSort = sort;

        if (_rank.Length < count)
            Array.Resize(ref _rank, Math.Max(count, _rank.Length * 2));

        _comparer.Configure(sort, nodes, values);

        for (int i = 0; i < count; i++)
            _rank[i] = _last.TryGetValue(nodes[i].Key, out Entry entry) ? entry.Position : int.MaxValue;
    }

    /// <summary>
    /// 给 index[start .. start + count) 这一组同级排好顺序。
    /// </summary>
    /// <param name="roots">这一组是根节点。根节点没有父 key，用节点自己的 key 核对。</param>
    /// <param name="parentKey">子节点组的父节点 key；roots 为 true 时忽略。</param>
    public void Sort(int[] index, int start, int count, bool roots, NodeRef[] nodes, ProcKey parentKey = default)
    {
        if (count <= 1) return;

        // 上一次就在这一组里的成员个数。换过组的节点（父进程退出被提升为根、搜索词变化后
        // 挂到新父节点下）虽然还有上一次的位置，但那位置属于旧的同级组：必须作废成
        // int.MaxValue，否则它会排到本组老成员前面，把老成员挤到 known 之后当成新成员
        // 按数值重插，“已有的行保持原顺序”的承诺就破了。
        // 每个节点只属于一个同级组，各组用到的下标互不重叠，所以就地改 _rank 是安全的。
        int known = 0;
        int end = start + count;

        for (int i = start; i < end; i++)
        {
            ProcKey key = nodes[index[i]].Key;

            if (_last.TryGetValue(key, out Entry entry) && entry.Parent == (roots ? key : parentKey))
                known++;
            else
                _rank[index[i]] = int.MaxValue;
        }

        if (_resort || known == 0)
        {
            // 整组按列排。全是新成员时也一样，没有“原顺序”可保留。
            _comparer.Sort(index, start, count);
            return;
        }

        // 按上一次位置排：老成员回到原顺序；新成员没有位置，排到最后（彼此按 PID）。
        _comparer.SortByPreviousPosition(index, start, count, _rank);

        // 新成员逐个按当前数值插进老成员之间，老成员之间相对不动。
        for (int i = start + known; i < end; i++)
            InsertByKey(index, start, i);
    }

    /// <summary>把 index[pos] 上的新成员移到老成员序列（index[start .. pos)）中按列该在的位置。</summary>
    private void InsertByKey(int[] index, int start, int pos)
    {
        int item = index[pos];
        int target = start;

        while (target < pos && _comparer.Compare(index[target], item) <= 0)
            target++;

        for (int i = pos; i > target; i--)
            index[i] = index[i - 1];

        index[target] = item;
    }

    /// <summary>
    /// 展平结束后调用：记下每个可见行的父节点和位置。
    /// 被折叠或过滤掉的行没有记录，下次再出现时按新成员处理。
    /// </summary>
    public void Remember(List<FlatNode> output)
    {
        _last.Clear();

        for (int i = 0; i < output.Count; i++)
        {
            FlatNode row = output[i];
            int depth = row.Depth;

            if (depth >= _keyAtDepth.Length)
                Array.Resize(ref _keyAtDepth, Math.Max(depth + 1, _keyAtDepth.Length * 2));

            // 前序保证：深度大于 0 的行，父节点就是它上方最近的那个更浅的行。
            _last[row.Key] = new Entry(depth == 0 ? row.Key : _keyAtDepth[depth - 1], i);
            _keyAtDepth[depth] = row.Key;
        }
    }
}
