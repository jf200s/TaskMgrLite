using TaskMgrLite.Core;

namespace TaskMgrLite.ViewModels;

/// <summary>
/// 进程数据层：ProcKey → 行、存活集合、展平输入节点表和同级排序取值表。
///
/// 只做“快照 / 假数据 → 表”的转换，不碰可见序列、折叠状态或视图；
/// 分开后 1Hz 路径的数据和视图两半可以各自演进。
/// 表以 <see cref="ProcessRowViewModel"/> 为值，所以属于 ViewModels 层而不是 Core；
/// 这里没有 WPF 依赖，selftest 可以直接喂 ProcessSample 验证。
/// </summary>
public sealed class ProcessRowTable
{
    private const double BytesToMb = 1024.0 * 1024.0;

    private readonly Dictionary<ProcKey, ProcessRowViewModel> _rowsByKey = new(1024);
    private readonly HashSet<ProcKey> _aliveKeys = new(1024);
    private readonly List<ProcKey> _deadKeys = new(64);
    private NodeRef[] _nodes = new NodeRef[1024];
    private NodeOrderValues[] _orderValues = new NodeOrderValues[1024];
    private string?[] _descriptions = new string?[1024];

    public int Count => _rowsByKey.Count;

    /// <summary>有效节点数；Nodes / OrderValues 的有效区间是 [0, NodeCount)。</summary>
    public int NodeCount { get; private set; }

    public NodeRef[] Nodes => _nodes;
    public NodeOrderValues[] OrderValues => _orderValues;

    /// <summary>与 Nodes 下标对齐的文件描述表，供树过滤直接传入复用，不逐帧分配。</summary>
    public string?[] Descriptions => _descriptions;

    /// <summary>只读视图，供按 key 解析行这类路径使用。</summary>
    public IReadOnlyDictionary<ProcKey, ProcessRowViewModel> Rows => _rowsByKey;

    public bool Contains(ProcKey key) => _rowsByKey.ContainsKey(key);

    /// <summary>本轮快照里是否还有这个 key。用于区分“进程退出”和“PID 被复用”。</summary>
    public bool IsAlive(ProcKey key) => _aliveKeys.Contains(key);

    public bool TryGet(ProcKey key, out ProcessRowViewModel row) =>
        _rowsByKey.TryGetValue(key, out row!);

    /// <summary>
    /// 应用一帧快照的节点部分：重填存活集合与展平输入，节点数跟快照一致。
    /// 行本身由 <see cref="UpdateRows"/> 就地更新，避免每帧新建对象。
    /// </summary>
    public void BeginSnapshot(ProcessSample[] buffer, int count)
    {
        EnsureCapacity(count);

        _aliveKeys.Clear();
        for (int i = 0; i < count; i++)
        {
            ProcessSample s = buffer[i];
            ProcKey key = new(s.Pid, s.CreateTime);
            _aliveKeys.Add(key);
            _nodes[i] = new NodeRef(key, s.ParentPid);
        }

        NodeCount = count;
    }

    /// <summary>
    /// 就地更新已有行、新增缺失行，并同步排序取值；返回本轮自己的样本（没有则为 null）。
    /// </summary>
    public ProcessSample? UpdateRows(ProcessSample[] buffer, int count, uint selfPid)
    {
        EnsureCapacity(count);

        ProcessSample? self = null;

        for (int i = 0; i < count; i++)
        {
            ProcessSample s = buffer[i];
            ProcKey key = new(s.Pid, s.CreateTime);

            if (!_rowsByKey.TryGetValue(key, out ProcessRowViewModel? row))
                _rowsByKey[key] = row = CreateRow(in s);

            row.CpuPercent = s.CpuPercent;
            row.MemoryMb = s.WorkingSetPrivate / BytesToMb;
            row.HandleCount = s.HandleCount;
            _orderValues[i] = new(s.Name, row.CpuPercent, row.MemoryMb, row.HandleCount);   // 同级排序取值，与行属性同源

            if (s.Pid == selfPid)
                self = s;
        }

        return self;
    }

    /// <summary>
    /// 移除所有不在存活集合里的行，被移除的行写进 removed（调用方负责从可见集合摘掉）。
    /// 表不认识 WPF 集合，所以这里只交出对象，不直接操作 Rows。
    /// </summary>
    public void RemoveDead(List<ProcessRowViewModel> removed)
    {
        removed.Clear();

        _deadKeys.Clear();
        foreach (KeyValuePair<ProcKey, ProcessRowViewModel> kv in _rowsByKey)
        {
            if (!_aliveKeys.Contains(kv.Key))
                _deadKeys.Add(kv.Key);
        }

        for (int i = 0; i < _deadKeys.Count; i++)
        {
            ProcKey key = _deadKeys[i];
            removed.Add(_rowsByKey[key]);
            _rowsByKey.Remove(key);
        }
    }

    /// <summary>假数据整批装载：清空旧表，按 items 重填行 / 节点 / 排序取值。</summary>
    public void Load((ProcessRowViewModel Row, NodeRef Node, NodeOrderValues Values)[] items)
    {
        _rowsByKey.Clear();
        _aliveKeys.Clear();
        EnsureCapacity(items.Length);

        for (int i = 0; i < items.Length; i++)
        {
            _rowsByKey[items[i].Row.KeyStruct] = items[i].Row;
            _nodes[i] = items[i].Node;
            _orderValues[i] = items[i].Values;
        }

        NodeCount = items.Length;
    }

    /// <summary>
    /// 重建可见序列前把描述缓存同步进 Nodes 对齐数组；假数据模式 source 为 null 时全置空。
    /// 只有树形搜索的 MarkIncluded 读这张表，调用方在平铺与无搜索帧传 false 跳过整轮 LRU 查找。
    /// </summary>
    public void SyncDescriptions(FileDescriptionService? source, bool needed)
    {
        if (!needed)
            return;

        for (int i = 0; i < NodeCount; i++)
            _descriptions[i] = source?.GetDescription(_nodes[i].Key);
    }

    private void EnsureCapacity(int count)
    {
        if (_nodes.Length < count)
            Array.Resize(ref _nodes, Math.Max(count, _nodes.Length * 2));
        if (_orderValues.Length < count)
            Array.Resize(ref _orderValues, Math.Max(count, _orderValues.Length * 2));
        if (_descriptions.Length < count)
            Array.Resize(ref _descriptions, Math.Max(count, _descriptions.Length * 2));
    }

    private static ProcessRowViewModel CreateRow(in ProcessSample s) => new(
        pid: s.Pid,
        parentPid: s.ParentPid,
        name: s.Name,
        depth: 0,
        createTime: s.CreateTime,
        startTime: ProcessTime.FromFileTime(s.CreateTime))
    {
        CpuPercent = s.CpuPercent,
        MemoryMb = s.WorkingSetPrivate / BytesToMb,
        HandleCount = s.HandleCount,
        CommandLine = string.Empty   // 进入可视区/被选中时由 RowDetailsLoader 懒加载
    };
}
