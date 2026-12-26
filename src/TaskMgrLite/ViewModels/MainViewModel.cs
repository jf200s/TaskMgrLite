using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using TaskMgrLite.Core;

namespace TaskMgrLite.ViewModels;

public enum MainSection
{
    Processes,
    Network
}

public sealed class MainViewModel : ObservableObject, IDisposable
{
    // --fake 压测用的假数据源；真实模式下不启动。
    private readonly FakeProcessData _fake = new();
    private readonly DispatcherTimer _statsTimer;
    private readonly bool _statsEnabled;
    private readonly bool _probeExit;
    private readonly uint _selfPid = (uint)Environment.ProcessId;
    private readonly Dispatcher _dispatcher;

    private ProcessCollector? _collector;

    // ---- 数据层：所有活着的进程 ----
    private readonly ProcessRowTable _table = new();

    // ---- 视图层：可见序列 + 折叠状态 ----
    private readonly TreeFlattener _flattener = new();
    private readonly TreeVisibility _visibility = new();
    private readonly HashSet<ProcKey> _syncScratch = new(1024);
    private readonly List<ProcessRowViewModel> _pendingAdds = new(1024);
    private readonly List<ProcessRowViewModel> _deadRows = new(64);

    // ---- 详情懒加载 + 统计 ----
    private readonly RowDetailsLoader _details;
    private readonly FileDescriptionService? _fileDescriptions;
    private readonly ProcessStatsReporter _stats;

    // ---- Round 3：结束进程 ----
    private readonly List<ProcKey> _killPlan = new(1024);
    private ProcessRowViewModel? _selectedRow;
    private bool _disposed;

    // 缓存委托：热路径上不产生闭包分配
    private readonly Predicate<ProcKey> _isDead;
    private readonly Func<ProcessRowViewModel, ProcKey> _keyOf;
    private readonly Func<ProcKey, ProcessRowViewModel> _resolveRow;

    private ProcessViewMode _viewMode = ProcessViewMode.Tree;

    // 顶层视图：进程 / 网络端口。切换只影响可见性和端口轮询，不动进程集合。
    private MainSection _section = MainSection.Processes;
    private NetworkViewModel? _network;

    private static readonly IReadOnlyDictionary<uint, ProcessIdentitySample> EmptyIdentitySnapshot =
        new Dictionary<uint, ProcessIdentitySample>();

    private IReadOnlyDictionary<uint, ProcessIdentitySample>? _identitySnapshot;

    // 列排序状态。属于视图层但不属于某个模式：平铺交给视图排序，
    // 树形只排同级、父子仍然相邻。挂在 VM 上，模式切换和提权恢复共用同一份事实。
    private SortState _sort = SortState.Empty;

    private int _uiPending;
    private bool _firstApplied;

    private readonly DispatcherTimer _searchDebounce;
    private string _searchText = string.Empty;
    private string _appliedSearchText = string.Empty;
    private string _statusText = "就绪";
    private readonly string _modeText;

    public MainViewModel(bool useRealData, bool stats, bool probeExit, UiState? restore = null)
    {
        UseRealData = useRealData;
        _statsEnabled = stats;
        _probeExit = probeExit;
        _modeText = useRealData ? "真实数据 · 1Hz 采集线程" : $"假数据 · {FakeProcessData.Total} 行（--fake）";
        _dispatcher = Dispatcher.CurrentDispatcher;

        // 提权重启恢复：直接初始化字段，不走 SearchText setter 的 150ms 防抖。
        if (restore is UiState state)
        {
            UiState normalized = state.Normalize();
            _searchText = normalized.SearchText;
            _appliedSearchText = normalized.SearchText;
            _viewMode = normalized.ViewMode;
            _sort = new SortState(normalized.SortKey, normalized.SortDirection);

            foreach (ProcKey key in normalized.Collapsed)
                _visibility.Collapsed.Add(key);
        }

        // 只分配一次，之后每帧复用
        _isDead = k => !_table.IsAlive(k);
        _keyOf = static r => r.KeyStruct;
        _resolveRow = k => _table.Rows[k];

        View = CollectionViewSource.GetDefaultView(Rows);
        View.Filter = FilterRow;

        _details = new RowDetailsLoader(_dispatcher, _table, UseRealData);
        _fileDescriptions = useRealData ? new FileDescriptionService(_dispatcher, _table.Contains, OnDescriptionsChanged) : null;
        _stats = new ProcessStatsReporter(_selfPid);

        ShowProcessesCommand = new RelayCommand(ShowProcesses);
        ShowNetworkCommand = new RelayCommand(ShowNetwork);

        _statsTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _statsTimer.Tick += OnStatsTick;

        _searchDebounce = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(150)
        };
        _searchDebounce.Tick += OnSearchDebounceTick;
    }

    public BulkObservableCollection<ProcessRowViewModel> Rows { get; } = new();
    public ICollectionView View { get; }

    /// <summary>
    /// 过滤条件真正落地（防抖 tick、View.Refresh 之后）时触发。窗口据此把列表滚回顶部：
    /// 过滤后集合变短，ScrollViewer 仍停在旧偏移上，虚拟化面板不会实现任何行，
    /// 用户看到的就是空白列表。
    /// </summary>
    public event EventHandler? FilterApplied;
    public bool UseRealData { get; }
    public string ModeText => _modeText;

    public bool IsTreeMode => _viewMode == ProcessViewMode.Tree;
    public string ModeLabel => IsTreeMode ? "切到平铺" : "切到树形";

    // 列头排序箭头用。树形下排序同样生效（只排同级），箭头不变暗。
    public string? SortKey => _sort.Key;
    public ListSortDirection SortDirection => _sort.Direction;

    public NetworkViewModel NetworkVM => _network ??= new NetworkViewModel(
        _dispatcher, GetIdentitySnapshot, ProcessIdentity.TryGetLiveCreateTime);
    public RelayCommand ShowProcessesCommand { get; }
    public RelayCommand ShowNetworkCommand { get; }

    public bool IsProcessView => _section == MainSection.Processes;
    public bool IsNetworkView => _section == MainSection.Network;

    public ProcessRowViewModel? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (!Set(ref _selectedRow, value)) return;

            OnPropertyChanged(nameof(HasSelection));

            if (value is not null)
                _details.Request(value);
        }
    }

    public bool HasSelection => _selectedRow is not null;

    /// <summary>只有真实数据模式才允许把 PID 发给内核读取命令/路径/用户。</summary>
    internal static bool ShouldLoadNative(bool useRealData) => useRealData;

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (!Set(ref _searchText, value)) return;

            // 打字期间只重置计时器，不碰集合视图；
            // 150ms 内没有新输入才真正应用过滤（树形重建可见序列，平铺 Refresh）。
            _searchDebounce.Stop();
            _searchDebounce.Start();
        }
    }

    private void OnSearchDebounceTick(object? sender, EventArgs e)
    {
        _searchDebounce.Stop();

        if (string.Equals(_appliedSearchText, _searchText, StringComparison.Ordinal))
            return;

        _appliedSearchText = _searchText;

        // 树形的可见序列只由匹配的行组成，过滤一变就必须整表重建；平铺只需让视图重新过滤。
        if (IsTreeMode) RebuildFromCurrentNodes(forceReset: true);

        View.Refresh();
        RefreshStatusText();   // 不等下一次快照，状态栏立刻反映过滤后的行数

        // 计数必须是过滤后的可见条数：平铺下 Rows 仍是全量、靠视图过滤隐藏；树形下 Rows 已是匹配集合。
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(IsEmptySearchResult));
        FilterApplied?.Invoke(this, EventArgs.Empty);
    }

    // 后台描述补齐后重算搜索：树形增量同步 Rows，平铺只刷 View；非搜索态无需刷新。
    private void OnDescriptionsChanged()
    {
        if (_disposed || string.IsNullOrWhiteSpace(_appliedSearchText)) return;
        if (IsTreeMode) RebuildFromCurrentNodes(); else View.Refresh();
        RefreshStatusText();
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(IsEmptySearchResult));
    }

    public string StatusText
    {
        get => _statusText;
        private set => Set(ref _statusText, value);
    }

    /// <summary>
    /// 过滤后的可见条数（ICollectionView 的 Count 已应用 FilterRow）。
    /// TotalCount 是过滤前的进程总数：树形搜索时 Rows 只含匹配行，总数不能从 Rows.Count 拿。
    /// </summary>
    public int VisibleCount => View is ListCollectionView view ? view.Count : Rows.Count;
    public int TotalCount => _table.Count;

    public string CountText => IsTreeMode
        ? $"{VisibleCount} / {_table.Count} 个进程"
        : $"{VisibleCount} 个进程";

    /// <summary>搜索有生效但一条也不匹配：列表需要明确说“没有匹配”，而不是留一片空白。</summary>
    public bool IsEmptySearchResult => VisibleCount == 0 && !string.IsNullOrWhiteSpace(_appliedSearchText);

    public void Start()
    {
        if (UseRealData)
        {
            StartCollector();
        }
        else
        {
            LoadFakeRows();
            TaskMgrLite.Diagnostics.StartupProbe.MarkDataReady();
            _fake.StartMutating(() => Rows);
        }

        if (_statsEnabled)
        {
            Log.WriteLine("[stats] 采样开始：专用工作集 / 工作集 / 私有提交 / Gen2 / 句柄 / 分配速率");
            _statsTimer.Start();
        }

        if (_probeExit)
        {
            var quit = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(3000)
            };
            quit.Tick += (_, _) =>
            {
                quit.Stop();
                Application.Current.Shutdown();
            };
            quit.Start();
        }
    }

    // ---------------- 采集线程 ----------------

    private void StartCollector()
    {
        _collector = new ProcessCollector(logStats: _statsEnabled);
        _collector.SnapshotReady += OnSnapshotReady;
        _collector.SampleFailed += OnSampleFailed;
        _collector.Start();
    }

    private void OnSampleFailed(uint status)
    {
        try
        {
            _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (!_disposed)
                    StatusText = $"采样失败：NTSTATUS 0x{status:X8}（保留上次数据）";
            }));
        }
        catch
        {
            // Dispatcher 关闭时不影响采集线程退出。
        }
    }

    private void OnSnapshotReady(ProcessSnapshot snapshot)
    {
        if (Interlocked.CompareExchange(ref _uiPending, 1, 0) != 0)
            return;

        try
        {
            _dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(PullSnapshot));
        }
        catch
        {
            // snapshot 仍归 SnapshotSlot 所有。这里只能让槽位丢弃当前最新快照，
            // 不能直接 snapshot.Release()，否则槽位会留下指向已复用缓冲的悬空引用。
            Interlocked.Exchange(ref _uiPending, 0);
            _collector?.DiscardLatest();
        }
    }

    private void PullSnapshot()
    {
        Interlocked.Exchange(ref _uiPending, 0);

        ProcessSnapshot? snapshot = _collector?.TakeLatest();
        if (snapshot is null) return;

        try
        {
            ApplySnapshot(snapshot);
        }
        finally
        {
            snapshot.Release();
        }
    }

    private void ApplySnapshot(ProcessSnapshot snapshot)
    {
        int count = snapshot.Count;
        ProcessSample[] buffer = snapshot.Buffer;
        _table.BeginSnapshot(buffer, count);
        _fileDescriptions?.EnqueueFromSnapshot(buffer, count);

        // 端口视图可见时，从这一帧不可变快照发布一份身份快照（创建时间 + 名字）。
        // 只在 1Hz 快照应用时做一次；2Hz 端口帧的后台线程通过 Volatile.Read 读取，
        // 不直接碰 _table —— _table 的设计假设全程只被 UI 线程访问。
        if (IsNetworkView)
            PublishIdentitySnapshot(snapshot);

        // 1) 已退出（含 PID 复用的旧 key）
        _table.RemoveDead(_deadRows);
        for (int i = 0; i < _deadRows.Count; i++)
        {
            ProcessRowViewModel row = _deadRows[i];
            _details.Forget(row.KeyStruct);
            _fileDescriptions?.Forget(row.KeyStruct);
            Rows.Remove(row);   // 树模式下不可见时是空操作
        }

        if (_selectedRow is not null && !_table.IsAlive(_selectedRow.KeyStruct))
            SelectedRow = null;

        // 2) 就地更新 / 新增
        if (_table.UpdateRows(buffer, count, _selfPid) is ProcessSample self)
            _stats.SetSelfSample(self);

        // 3) 先剪掉已退出 / 被 PID 复用顶掉的 key。
        //    “最后一个子进程退出”的叶子剪枝要等展平后拿到本轮 parentsWithChildren 再做。
        CollapseState.Prune(_visibility.Collapsed, _isDead);

        // 4) 重建可见序列（树或平铺）
        RebuildFromCurrentNodes();

        RefreshStatusText();

        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(IsEmptySearchResult));

        if (!_firstApplied)
        {
            _firstApplied = true;
            TaskMgrLite.Diagnostics.StartupProbe.MarkDataReady();
            if (_statsEnabled)
                _stats.LogFirstSnapshotCrossCheck(_table.Count);
        }
    }

    // ---------------- Round 3：命令行 / 结束进程 ----------------

    /// <summary>UI 层只在行进入可视区或选中时调用。缓存命中会同步回填。</summary>
    public void RequestCommandLine(ProcessRowViewModel row) => _details.RequestCommandLine(row);

    public Task<ProcessDetailsResult> GetDetailsAsync(ProcessRowViewModel row) => _details.GetDetailsAsync(row);

    /// <summary>空白处右键“刷新”：唤醒采集线程立即采一次，不改变 1Hz 节拍。</summary>
    public void RequestRefresh()
    {
        if (UseRealData)
        {
            _collector?.RequestRefresh();
            StatusText = "刷新请求已发送";
        }
        else
        {
            LoadFakeRows();
        }
    }

    /// <summary>
    /// 按当前快照生成结束计划并后台执行。
    /// 单杀只包含根；树杀用快照 DFS 后序，后代先于祖先。
    /// 计划在 UI 线程生成并复制，随后 UI 可以继续接收新快照。
    /// </summary>
    public async Task<KillReport> KillAsync(ProcessRowViewModel row, bool tree)
    {
        ProcKey root = row.KeyStruct;

        if (!UseRealData)
            return new KillReport(new[] { new KillOutcome(root, KillStatus.NotSupported, 0) });

        if (!_table.TryGet(root, out ProcessRowViewModel current) ||
            !ReferenceEquals(current, row))
        {
            return new KillReport(new[] { new KillOutcome(root, KillStatus.AlreadyExited, 0) });
        }

        _killPlan.Clear();

        if (tree)
        {
            if (!_flattener.TryCollectSubtreePostOrder(_table.Nodes, _table.NodeCount, root, _killPlan))
                return new KillReport(new[] { new KillOutcome(root, KillStatus.AlreadyExited, 0) });
        }
        else
        {
            _killPlan.Add(root);
        }

        ProcKey[] keys = _killPlan.ToArray();
        KillReport report = await Task.Run(() => ProcessTerminator.KillMany(keys, _selfPid));

        StatusText = $"{(tree ? "结束进程树" : "结束进程")} · 成功 {report.Succeeded} / 失败 {report.Failed}";
        return report;
    }

    /// <summary>提权重启前抓取最小 UI 状态；包含搜索词、模式、折叠集合和列排序。</summary>
    public UiState CaptureUiState()
    {
        var collapsed = new ProcKey[_visibility.Collapsed.Count];
        _visibility.Collapsed.CopyTo(collapsed);
        return new UiState(
            _searchText,
            _viewMode,
            collapsed,
            DateTime.UtcNow,
            _sort.Key,
            _sort.Direction);
    }

    private void ShowProcesses()
    {
        if (_section == MainSection.Processes) return;
        _section = MainSection.Processes;
        _network?.Deactivate();
        OnPropertyChanged(nameof(IsProcessView));
        OnPropertyChanged(nameof(IsNetworkView));
    }

    private void ShowNetwork()
    {
        if (_section == MainSection.Network) return;
        _section = MainSection.Network;
        if (UseRealData) NetworkVM.Activate();
        else NetworkVM.ShowUnavailable("假数据模式不读取真实端口");
        OnPropertyChanged(nameof(IsProcessView));
        OnPropertyChanged(nameof(IsNetworkView));
    }

    /// <summary>
    /// 端口视图的身份快照：PID → (创建时间, 显示名)。供端口轮询的后台线程核验
    /// owner PID 没有被复用，不直接碰 _table —— _table 只在 UI 线程访问。
    /// Volatile.Read 配 PublishIdentitySnapshot 的 Volatile.Write，保证读到的
    /// 是完整发布的快照，不是半初始化的对象。
    /// </summary>
    private IReadOnlyDictionary<uint, ProcessIdentitySample> GetIdentitySnapshot() =>
        Volatile.Read(ref _identitySnapshot) ?? EmptyIdentitySnapshot;

    /// <summary>从当前快照发布一份身份快照（1Hz，端口视图可见时），供上面的 Volatile.Read 读取。</summary>
    private void PublishIdentitySnapshot(ProcessSnapshot snapshot) =>
        Volatile.Write(ref _identitySnapshot, PortOwnerIdentity.CaptureKnownProcesses(snapshot));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _network?.Dispose();
        _fake.StopMutating();
        _statsTimer.Stop();
        _searchDebounce.Stop();
        _details.Dispose();
        _stats.Dispose();
        _fileDescriptions?.Dispose();
        if (_collector is not null)
        {
            _collector.SampleFailed -= OnSampleFailed;
            _collector.Dispose();
        }
    }

    // ---------------- 树 / 平铺 ----------------

    /// <summary>
    /// 从当前节点集重建可见序列。只依赖节点表、折叠状态、视图模式、排序和搜索词，
    /// 不依赖快照，所以折叠、切模式、排序、搜索都能立刻生效。
    ///
    /// 展平会顺便更新“当前有子节点”的集合；叶子剪枝在 <see cref="TreeVisibility.Rebuild"/> 里完成。
    /// forceReset 用于整表换序（切模式、换排序列、改搜索词）：一次 Reset 比几百次 Move 便宜得多；平时增量同步。
    /// </summary>
    private void RebuildFromCurrentNodes(bool forceReset = false)
    {
        _table.SyncDescriptions(_fileDescriptions);
        _visibility.Rebuild(_flattener, _table.Nodes, _table.NodeCount, _viewMode,
            _sort, _table.OrderValues, _appliedSearchText, _table.Descriptions);

        List<FlatNode> desired = _visibility.Desired;

        // 批量 ReplaceAll 会触发 Reset，ListView 可能清掉选中项。
        // 如果原来的选中行仍在新可见序列里，重建结束后把它补回来。
        ProcessRowViewModel? keepSelected = _selectedRow;
        bool restoreSelection = keepSelected is not null &&
                                _visibility.DesiredKeys.Contains(keepSelected.KeyStruct);

        if (Rows.Count == 0 && desired.Count > 0)
        {
            // 首屏一次 Reset，避免 500 次逐条通知
            _pendingAdds.Clear();
            for (int i = 0; i < desired.Count; i++)
                _pendingAdds.Add(_table.Rows[desired[i].Key]);
            Rows.AddRangeReset(_pendingAdds);

            // 恢复模式下首屏直接按保存的排序显示。这里只管平铺视图；树形的顺序在展平时已按同级排好。
            ApplyStoredSort();
        }
        else
        {
            VisibleListSync.Apply(
                Rows,
                _visibility.DesiredKeys,
                _keyOf,
                _resolveRow,
                _syncScratch,
                bulkThreshold: 32,
                bulkBuffer: _pendingAdds,
                replaceAll: Rows.ReplaceAll,
                forceReplaceAll: forceReset);
        }

        for (int i = 0; i < desired.Count; i++)
        {
            ProcessRowViewModel row = Rows[i];
            FlatNode node = desired[i];
            row.Depth = node.Depth;
            row.HasChildren = node.HasChildren;
            row.IsExpanded = !_visibility.Collapsed.Contains(node.Key);
        }

        if (restoreSelection && !ReferenceEquals(_selectedRow, keepSelected))
            SelectedRow = keepSelected;
    }

    public void ToggleExpanded(ProcessRowViewModel row)
    {
        if (_viewMode != ProcessViewMode.Tree) return;

        ProcKey key = row.KeyStruct;
        if (!_table.Contains(key)) return;

        // 当前已折叠 → 目标展开；当前已展开 → 目标折叠。
        SetExpanded(row, expand: _visibility.Collapsed.Contains(key));
    }

    /// <summary>
    /// 显式设置展开状态。返回 false 表示没有状态变化（叶子、旧行、已经处于目标状态）。
    /// 折叠当前选中行的祖先时，选中迁移到被折叠的节点，详情面板不清空。
    /// </summary>
    public bool SetExpanded(ProcessRowViewModel row, bool expand)
    {
        if (_viewMode != ProcessViewMode.Tree) return false;

        ProcKey key = row.KeyStruct;

        // 点击可能落在上一帧的行上：快照刚把进程删掉、或刚删掉最后一个子进程，
        // WPF 还没来得及移除容器。这里必须用当前快照的权威集合再校验一次。
        if (!_table.Contains(key) || !_visibility.HasChildren(key))
            return false;

        bool migrate = !expand &&
                       TreeSelection.ShouldMoveSelection(_visibility.Desired, key, _selectedRow?.KeyStruct);

        if (!CollapseState.Set(_visibility.Collapsed, key, expand, _visibility.ParentsWithChildren))
            return false;

        RebuildFromCurrentNodes();
        OnPropertyChanged(nameof(CountText));

        // 先重建再设选中：ListView 删除被隐藏的行时会把 TwoWay 绑定清成 null。
        if (migrate)
            SelectedRow = row;

        RefreshStatusText();
        return true;
    }

    public void SetTreeMode()
    {
        if (_viewMode == ProcessViewMode.Tree) return;

        _viewMode = ProcessViewMode.Tree;

        // 树形顺序来自展平结果，视图自带的排序必须撤掉，否则会把父子行重新打散。
        // 排序条件保留在 _sort：同级按它排，切回平铺时原样交给视图。
        if (View is ListCollectionView view && view.SortDescriptions.Count > 0)
        {
            using (view.DeferRefresh())
                view.SortDescriptions.Clear();
        }

        RebuildFromCurrentNodes(forceReset: true);

        OnPropertyChanged(nameof(IsTreeMode));
        OnPropertyChanged(nameof(ModeLabel));
        OnPropertyChanged(nameof(CountText));

        RefreshStatusText();
    }

    public void SetFlatMode()
    {
        if (_viewMode == ProcessViewMode.Flat) return;

        _viewMode = ProcessViewMode.Flat;
        RebuildFromCurrentNodes(forceReset: true);

        // 回到平铺时把排序交还给视图，避免“切一趟树形排序就丢了”。
        ApplyStoredSort();

        OnPropertyChanged(nameof(IsTreeMode));
        OnPropertyChanged(nameof(ModeLabel));
        OnPropertyChanged(nameof(CountText));

        RefreshStatusText();
    }

    public void ApplySort(SortState sort)
    {
        // 先落排序字段再刷新，视图和树形重建都用新排序，避免“先按旧序排一遍、再按新序排一遍”。
        _sort = sort;
        OnPropertyChanged(nameof(SortKey));
        OnPropertyChanged(nameof(SortDirection));

        // 平铺交给视图排序；树形只重排同级，不切模式。
        if (_viewMode == ProcessViewMode.Flat) ApplyStoredSort();
        else RebuildFromCurrentNodes(forceReset: true);

        RefreshStatusText();
    }

    /// <summary>状态栏跟随当前模式。切模式、改排序、改搜索词之后调用；每秒快照也会刷新一次。</summary>
    private void RefreshStatusText() =>
        StatusText = IsTreeMode
            ? ProcessStatusText.Tree(Rows.Count, _table.Count, _visibility.Collapsed.Count, _sort)
            : ProcessStatusText.Flat(
                VisibleCount,
                _table.Count,
                !string.IsNullOrWhiteSpace(_appliedSearchText),
                _sort);

    /// <summary>列头点击：同一列在升序/降序之间翻转，换一列则从默认方向开始。两种模式下都就地生效。</summary>
    public void ToggleSort(string propertyName) => ApplySort(_sort.Next(propertyName));

    /// <summary>把排序条件交给平铺视图。树形或无排序时是空操作：树形顺序来自展平结果。</summary>
    private void ApplyStoredSort()
    {
        if (!_sort.ShouldApply(_viewMode)) return;
        if (View is not ListCollectionView view) return;

        string key = _sort.Key!;

        using (view.DeferRefresh())
        {
            view.SortDescriptions.Clear();
            view.SortDescriptions.Add(new SortDescription(key, _sort.Direction));
        }
    }

    // ---------------- 假数据（UI 压测用） ----------------

    /// <summary>造数在 FakeProcessData 里；把行装进表这一步与真实快照共用同一套结构。</summary>
    private void LoadFakeRows()
    {
        SelectedRow = null;
        _visibility.Collapsed.Clear();

        _table.Load(_fake.Build());

        RebuildFromCurrentNodes();
        OnPropertyChanged(nameof(CountText));

        StatusText = _fake.Description;
    }

    // ---------------- 统计 ----------------

    private void OnStatsTick(object? sender, EventArgs e) =>
        _stats.Tick(UseRealData, Rows.Count, _table.Count, _visibility.Collapsed.Count);

    // ---------------- 过滤 ----------------

    private bool FilterRow(object obj) =>
        obj is ProcessRowViewModel row &&
        ProcessFilter.Matches(
            row.Name, row.Pid, _fileDescriptions?.GetDescription(row.KeyStruct), _appliedSearchText);
}
