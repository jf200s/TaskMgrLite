using System.ComponentModel;

namespace TaskMgrLite.Core;

/// <summary>
/// 树形下的同级排序：根节点一组，每个父节点的子节点各一组。
///
/// 只决定同级之间谁先谁后，前序结构不变，父子仍然相邻。
/// 按列排序时，列值相同的行按 PID、创建时间决出确定顺序，所以结果与系统枚举顺序无关，
/// 也不会在两个相等的行之间来回跳。
///
/// 自己实现排序而不用 Array.Sort：后者在这个运行时上每次调用都会分配，
/// 而展平在 1Hz 热路径上，稳定状态必须零分配。
/// 实例由 <see cref="SiblingLayout"/> 持有并跨调用复用。
/// </summary>
public sealed class SiblingComparer
{
    // 不超过这个长度的同级组用插入排序：顺序基本不变时只做 n-1 次比较、零次移动，
    // 正是 1Hz 重排的常态。更长的组（成百上千个子进程）走堆排序，保证 O(n log n)。
    private const int InsertionThreshold = 64;

    private NodeRef[] _nodes = Array.Empty<NodeRef>();
    private NodeOrderValues[] _values = Array.Empty<NodeOrderValues>();
    private string? _key;
    private bool _descending;

    // 非 null 时处于“按上一次位置排序”模式，忽略排序列。
    private int[]? _rank;

    /// <summary>按列排序：绑定本轮数据。被排序的下标数组里的值，就是 nodes / values 的下标。</summary>
    public void Configure(SortState sort, NodeRef[] nodes, NodeOrderValues[] values)
    {
        _key = sort.Key;
        _descending = sort.Direction == ListSortDirection.Descending;
        _nodes = nodes;
        _values = values;
        _rank = null;
    }

    /// <summary>原地排序 index[start .. start + count)，按列。</summary>
    public void Sort(int[] index, int start, int count)
    {
        if (count <= 1) return;

        if (count <= InsertionThreshold)
            InsertionSort(index, start, count);
        else
            HeapSort(index, start, count);
    }

    /// <summary>原地排序 index[start .. start + count)，按上一次位置（rank 越小越靠前）。只对这一次调用生效。</summary>
    public void SortByPreviousPosition(int[] index, int start, int count, int[] rank)
    {
        _rank = rank;
        Sort(index, start, count);
        _rank = null;
    }

    /// <summary>负数表示 a 排在 b 前面。</summary>
    public int Compare(int a, int b)
    {
        int primary;

        if (_rank is not null)
        {
            primary = _rank[a].CompareTo(_rank[b]);
        }
        else
        {
            primary = KeyDifference(a, b);

            // 方向只作用于排序列；决胜顺序（PID、创建时间）始终升序。
            if (primary != 0 && _descending)
                primary = -primary;
        }

        if (primary != 0)
            return primary;

        int pid = _nodes[a].Key.Pid.CompareTo(_nodes[b].Key.Pid);
        return pid != 0
            ? pid
            : _nodes[a].Key.CreateTime.CompareTo(_nodes[b].Key.CreateTime);
    }

    private int KeyDifference(int a, int b)
    {
        // 没有选排序列（或列不可排序）时先比名称，等价于“名称、PID 稳定排序”。
        return _key switch
        {
            "Pid" => _nodes[a].Key.Pid.CompareTo(_nodes[b].Key.Pid),
            "ParentPid" => _nodes[a].ParentPid.CompareTo(_nodes[b].ParentPid),
            "CpuPercent" => _values[a].CpuPercent.CompareTo(_values[b].CpuPercent),
            "MemoryMb" => _values[a].MemoryMb.CompareTo(_values[b].MemoryMb),
            "HandleCount" => _values[a].HandleCount.CompareTo(_values[b].HandleCount),
            _ => string.Compare(_values[a].Name, _values[b].Name, StringComparison.OrdinalIgnoreCase)
        };
    }

    private void InsertionSort(int[] index, int start, int count)
    {
        int end = start + count;

        for (int i = start + 1; i < end; i++)
        {
            int current = index[i];
            int j = i - 1;

            while (j >= start && Compare(index[j], current) > 0)
            {
                index[j + 1] = index[j];
                j--;
            }

            index[j + 1] = current;
        }
    }

    private void HeapSort(int[] index, int start, int count)
    {
        for (int root = count / 2 - 1; root >= 0; root--)
            SiftDown(index, start, root, count);

        for (int end = count - 1; end > 0; end--)
        {
            (index[start], index[start + end]) = (index[start + end], index[start]);
            SiftDown(index, start, 0, end);
        }
    }

    /// <summary>把以 root 为根的子树下沉，维护 [start, start + count) 内的大顶堆。</summary>
    private void SiftDown(int[] index, int start, int root, int count)
    {
        while (root * 2 + 1 < count)
        {
            int child = root * 2 + 1;

            if (child + 1 < count && Compare(index[start + child], index[start + child + 1]) < 0)
                child++;

            if (Compare(index[start + root], index[start + child]) >= 0)
                return;

            (index[start + root], index[start + child]) = (index[start + child], index[start + root]);
            root = child;
        }
    }
}
