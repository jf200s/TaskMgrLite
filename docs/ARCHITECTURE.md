# 架构说明

本文描述当前代码的结构：模块划分、数据流、线程模型和约束，对应 2026-12-31 的代码。设计取舍的来龙去脉在 `docs/design/`（索引见 [design/README.md](design/README.md)），用法和命令行参数在 [README.md](../README.md)，文件规模与拆分规则在 [CODE_STANDARDS.md](CODE_STANDARDS.md)。这些内容本文只引用，不复制。

## 1. 总览

TaskMgrLite 是零 NuGet 依赖的 WPF 桌面程序（`net11.0-windows`），由 `TaskMgrLite`（WPF 应用）、`TaskMgrLite.Core`（纯逻辑类库）和 `tests\TaskMgrLite.Tests`（自检与诊断 runner）三个工程组成，解决方案为 `TaskMgrLite.sln`。结构上是**分层 MVVM 加三条互不共享的采集管线**：

```
MainWindow（外壳：左侧导航、分区切换、右键菜单、Toast、DWM 外观）
├─ 进程视图（MainWindow.xaml，常驻）
│    MainViewModel ─ ProcessRowTable ─ TreeVisibility ─ VisibleListSync ─ Rows
│        ▲ 池化快照，SnapshotSlot 交接所有权
│    ProcessCollector（专用线程，默认 1Hz，可调）
│    RowDetailsLoader ─ CommandLineService / ProcessDetailsService（各一个 worker 线程，按需）
│    FileDescriptionService（一个 worker 线程，先有限预热，搜索生效后再加载当前集合）
├─ 网络端口视图（Views/NetworkView，激活期间才轮询）
│    NetworkViewModel ─ NetworkPortListSync
│        ▲ PortSnapshot，发布后不再修改
│    PortReader.ReadAll（线程池，默认 2Hz，可调）
└─ 性能视图（Views/PerformanceView，激活期间才采集）
     PerformanceViewModel（拥有采集线程，默认 1Hz，可调；60 点历史 + Polyline）
         ▲ MetricsSnapshot 结构体，UI 定时器拉取
     MetricsCollector（被动采集器，没有线程）─ DxCoreGpuMonitor / SystemDiskReader / NetworkThroughputReader
```

- **分层方向**：`App` / `MainWindow` → `Views` → `ViewModels` → `Core` → `Interop` → Win32 / ntdll。外层可以引用内层，`Core/` 不得出现任何 UI 类型（见 §12）。`Diagnostics/` 是横切的一层，不在这条链上（见 §2）。
- **线程**：后台只产出帧或读取结果，集合变更和状态修改全部在 UI 线程。进程和性能各有一个专用线程；端口是线程池上的单飞 async 循环；懒加载（含按搜索触发的文件描述读取）和结束进程各走自己的后台线程或 `Task.Run`。
- **身份**：进程视图里跨帧引用进程一律用 `ProcKey = (Pid, CreateTime)`，不用裸 PID。端口行的结构 Key 仍含 PID，但 owner 名称每轮核验当前创建时间，并使用有界的 `PID + 创建时间` 缓存。
- **构造**：没有 DI 容器，对象图全部手动 `new`；CI 按 `TaskMgrLite.Core` → `TaskMgrLite` → `tests\TaskMgrLite.Tests` 的顺序构建，测试工程通过 `ProjectReference` 间接引用 Core 类库。

## 2. 目录与职责

| 位置 | 职责 | 主要类型 |
|---|---|---|
| `App.xaml(.cs)` | 入口：解析参数、初始化日志、按运行模式分流、构造 VM 和主窗口 | `App` |
| `MainWindow.xaml(.cs)` | 外壳与进程视图：导航、分区切换、设置入口、列头排序、右键菜单、Toast、DWM 外观 | `MainWindow` |
| `Views/` | 网络端口、性能两个 `UserControl`，设置对话框，键盘导航接线，以及共用的列头排序键 | `NetworkView`、`PerformanceView`、`SettingsWindow`、`ProcessListKeyboardNavigation`、`SortHeaderInfo` |
| `ViewModels/` | UI 线程上的编排与状态 | 见下表 |
| `src/TaskMgrLite.Core/` | 纯逻辑与原生数据读取的类库工程，不引用 UI 类型，可脱离窗口运行；`Interop/` 也在这里 | 见下表 |
| `Core/`（应用内） | 只剩 `ElevationHelper`：需要以新参数重启应用，属于应用生命周期 | `ElevationHelper` |
| `src/TaskMgrLite.Core/Interop/` | P/Invoke 声明、结构体和偏移常量（`internal`） | `NativeMethods`、`PortNative`、`MetricsNative`、`DxCoreNative` |
| `Diagnostics/` | 启动打点；搜索滚动的真实窗口回归。横切的一层：可以引用 `ViewModels`，反过来只有 `StartupProbe` 的静态打点被 `MainViewModel` 调用 | `StartupProbe`、`SearchScrollDiagnostics` |
| `Themes/`、`Converters/` | 暗色样式与共享的 `SortHeaderTemplate`；排序箭头转换器 | `SortArrowConverter` |
| `tests/TaskMgrLite.Tests/` | 自检与诊断（不进入发布包）：`SelfTest*.cs` 与 `PerfDiagnostics`、`Round3Diagnostics`、`Round4Diagnostics`、`ListSyncBenchmark` | 见 §12 与 `tests\TaskMgrLite.Tests\Program.cs` |

| 层 | 领域 | 类型 |
|---|---|---|
| `ViewModels/` | 进程视图 | `MainViewModel`、`ProcessRowTable`、`ProcessRowViewModel` |
| | 懒加载 | `RowDetailsLoader`、`CommandLineService`、`ProcessDetailsService`、`FileDescriptionService` |
| | 网络端口 | `NetworkViewModel`、`NetworkPortListSync`、`NetworkPortRowViewModel` |
| | 性能 | `PerformanceViewModel` |
| | 基础设施 | `ObservableObject`、`RelayCommand`、`BulkObservableCollection`、`FakeProcessData` |
| `Core/` | 进程采集 | `ProcessCollector`、`ProcessEnumerator`、`ProcessSnapshot`、`SnapshotSlot`、`ProcKey`、`ProcessIdentity` |
| | 树与可见行 | `TreeVisibility`、`TreeFlattener`、`SiblingComparer`、`SiblingLayout`、`CollapseState`、`TreeSelection`、`VisibleListSync`、`SortState`、`NodeOrderValues`、`TreeOrderOptions`、`ProcessFilter`、`ProcessViewMode`、`ListNavigation`、`TypeAheadMatcher` |
| | 懒加载读取 | `CommandLineReader`、`CommandLineCache`、`LruCache`、`ProcessDetailsReader`、`FileDescriptionReader`、`FileDescriptionCache`、`SeDebugProcessOpener` |
| | 结束进程与提权 | `ProcessTerminator`、`ExplorerLauncher`、`UiState`、`UiStateStore`（`ElevationHelper` 在应用工程 `Core/` 下，见上表） |
| | 端口 | `PortReader`、`PortSnapshot`、`PortEntry`、`PortKey`、`PortQueryResult`、`PortOwnerIdentity`、`PortOwnerIdentityCache` |
| | 设置 | `AppSettings`、`AppSettingsStore`、`PollingRate` |
| | 性能 | `MetricsCollector`、`MetricsSession`、`DxCoreGpuMonitor`、`SystemDiskReader`、`NetworkThroughputReader`、`MemorySpeedReader` |
| | 日志、文案与状态 | `Log`、`ProcessStatusText`、`ProcessTime`、`ProcessStatsReporter`、`SelfMetrics` |

`ProcessRowTable` 属于 `ViewModels/` 而不是 `Core/`：它持有行对象，而 `Core/` 不能引用 `ViewModels/`。树和可见行的纯计算因此全部放在 `Core/`，通过 `ProcKey`、`NodeRef` 和 `NodeOrderValues` 与行表交接。

仓库根下是 `TaskMgrLite.sln`，另有 `scripts/`（构建、检查、发布、UIA 回归）、`tools/ShellMcp`（独立的最小 stdio MCP server）和 `docs/`。`artifacts/`、`traces/` 是测试证据，不是源码。

## 3. 启动与运行模式

```
Log.Initialize
→ 按参数恢复 UiState（--restore-ui= 读回指定文件；--diag-search-restore 先写一份固定的种子状态再读回）
→ StartupProbe.Begin
→ AppSettingsStore.Load() 读回自定义轮询间隔（文件缺失、损坏或版本不符回落默认值）
→ new MainViewModel(useRealData, stats, probeExit, restore, settings)
→ vm.StartData()（首份采集与窗口 XAML 初始化并行，幂等入口见 MainViewModel.Startup.cs）
→ new MainWindow { DataContext = vm }（构造时只保留名称列，其余列保留原对象延迟补回）
→ window.Closed 挂 vm.Dispose；window.Loaded 挂 vm.Start()、vm.ApplyLatestSnapshot() 和后补列调度
→ StartupProbe.Attach(window)
→ window.Show()
```

- 命令行参数表见 README。`--restore-ui=<路径>` 不在那张表里：它是内部参数，由提权重启生成（§8）。按是否建窗口分三类：

| 模式 | 窗口 | 退出码 |
|---|---|---|
| `--selftest`、`--diag-round3`、`--diag-round4`、`--diag-perf`、`--diag-bench` | 不建 | 失败用例数；自检套件自身抛异常为 99 |
| `--diag-search`、`--diag-search-restore`、`--diag-search-empty` | 建，跑完即退 | 0 或 1 |
| 默认、`--fake`、`--stats`、`--probe-exit` | 建 | 0 |

- 启动耗时里的首帧由两半拼成：`StartupProbe.Attach` 订阅渲染回调，首个快照应用时 `MarkDataReady` 打点。去掉任何一半都能编译通过，但 `scripts/check.ps1` 的启动步骤会失败。
- 进程首屏采用渐进呈现：窗口构造时暂存并移除六个次要列，只让名称列参与第一次真实列表布局；名称列首帧的 `CompositionTarget.Rendering` 之后再以 `Loaded` 优先级把原列对象补回（不再用 `ApplicationIdle` 排队，那里会被启动期的后台回调挤后几十毫秒）。PID、父 PID、CPU、内存、句柄和命令行六个后补列都使用 `DisplayMemberBinding`，只有名称列保留树形模板；后补文本沿用列表的隐式样式，父 PID 和句柄在文本 `Loaded` 时按绑定路径恢复原 `TextMuted` 配色，命令行在同一时机恢复左对齐、灰色、截断和整行 ToolTip，不为它们回退到完整单元格模板。`first-frame-ms` 表示真实名称列表可操作的首帧，`columns-frame` 表示七列完整显示后的首帧，两者分别记录，不能混用或只报较快的一项。
- 首帧前 DWM 会用窗口重定向表面的填充色绘制尚未画过的内容，默认是白色——这是启动瞬间白色空壳的根因（主题、Mica、`CompositionTarget.BackgroundColor` 都无关）。`OnSourceInitialized` 用未文档化的 `SetWindowCompositionAttribute` + `WCA_REDIRECTIONBITMAP_FILL_COLOR`（0x23，Windows 11 24H2 起接受，旧系统返回 false 静默忽略）把它设成 `#141417`，与窗口背景一致。
- **日志**（`src/TaskMgrLite.Core/Log.cs`）没有级别，靠 `[boot]`、`[collector]`、`[enum]` 这类标签区分。写到 `%TEMP%\TaskMgrLite\run.log` 和 exe 目录下的 `logs\run.log`，指定模式下同时附加控制台。文件每次启动清空，退出或致命异常时才 Flush，进程被强杀会丢最后几行。

## 4. 外壳与分区切换

- 左侧导航是三个 `RadioButton`（进程、网络端口、性能），右侧三个宿主容器并列，靠改 `Visibility` 切换。
- `MainSection` 枚举包含 `Processes`、`Network` 和 `Performance`。`MainViewModel` 通过三个命令维护互斥的顶层分区状态，并统一拥有三个 VM 的生命周期：`NetworkVM` / `PerformanceVM` 懒创建，切分区时由对应命令激活或停用，`Dispose` 时一并释放（`PerformanceVM` 也随 `MainViewModel` 的释放）。`NetworkView` 和 `PerformanceView` 也只由 `MainWindow.Navigation` 在首次进入对应分区时创建并注入 `DataContext`，隐藏页面不占启动路径；窗口还负责宿主容器可见性和打开设置对话框。
- 切走即停：切到进程或网络时先停性能采集，切到性能时停掉端口轮询，再激活性能页。进程采集不受分区影响，始终常驻（§11）。
- `IsProcessView`、`IsNetworkView` 和 `IsPerformanceView` 反映当前顶层分区，状态恢复和 UI 导航共用同一份事实。
- 左侧导航底部有“设置”按钮，打开 `Views/SettingsWindow` 模态对话框（`MainWindow.OnSettingsClick`）：三条管线的轮询间隔分别输入、校验（`AppSettings.TryParse` / `TryCreate`，范围 200–10000ms）并保存到 `%LOCALAPPDATA%\TaskMgrLite\settings.json`（`AppSettingsStore`）。`MainViewModel.ApplySettings` 落地后立即把新间隔直接下发到三条管线（`ProcessCollector.SetInterval` / `NetworkViewModel.SetInterval` / `PerformanceViewModel.SetInterval`）。`App.OnStartup` 在构造 VM 前用 `AppSettingsStore.Load()` 读回设置；文件缺失、损坏或版本不符回落默认值。`--fake` 的进程列表仍按 1Hz 改写，不受进程设置影响。
- 没有单实例限制，也没有 app.manifest。提权不在启动时声明，而是失败后的“提权重启”（§8）。

## 5. 进程采集管线（默认 1Hz，可在设置中调整）

```
采集线程 TaskMgrLite.Collector（专用 Thread，BelowNormal）
  NtQuerySystemInformation(SystemProcessInformation)
  → ProcessEnumerator 按 x64 / ARM64 固定偏移直读 → ProcessSample[]（池化缓冲）
  → ProcessSnapshot → SnapshotSlot.Publish（覆盖并释放旧快照）→ SnapshotReady 事件
UI 线程
  OnSnapshotReady：_uiPending 单飞门 → Dispatcher.BeginInvoke(DataBind, PullSnapshot)
  PullSnapshot：Take 拿走所有权 → ApplySnapshot → finally Release
```

- **节拍**：`Stopwatch` 按绝对时刻累加，采集耗时不累积漂移。等待切成最多 500ms 的片，以便及时响应停止、手动刷新和间隔修改（`SetInterval` 经 `_intervalChanged` 事件唤醒并立即按新节拍对齐；小于 500ms 的自定义间隔由 `Math.Min(nextDue - now, 500)` 保证不被切大）；落后超过两倍当前间隔就重新对齐，不补跑。
- **解析**：缓冲从 1MiB 起，不够就翻倍，上限 64MiB，增长时先分配新的再释放旧的。稳态下几乎没有托管分配，只有新进程的进程名需要物化成 string 并缓存。畸形缓冲只允许停止或清零，不抛异常。
- **快照**：`ProcessSnapshot` 持有的是池化数组，有效区间是 `[0, Count)`，只在未 `Release` 期间有效。**不可变靠的是所有权约定，不是数据结构。**
- **所有权**（`src/TaskMgrLite.Core/SnapshotSlot.cs`）：
  1. 快照在槽里时，任何人都不能直接 `Release()`，否则池会复用缓冲，槽里留下悬空引用。
  2. `Take()` 之后所有权归 UI，UI 必须释放，写在 `PullSnapshot` 的 `finally` 里。
  3. UI 不接管时只能走 `DiscardLatest()`，例如 `BeginInvoke` 失败。
- **背压**：槽位覆盖式只留最新一帧；`_uiPending` 保证 UI 线程最多挂一个待处理的拉取；连续的手动刷新合并成一次。
- **`ApplySnapshot` 的固定顺序**：行表标记存活 → 仅在搜索生效时把当前集合送入文件描述队列 → 清死行缓存（不在 `Rows` 里预删，可见行交给 `VisibleListSync` 按 key 差分删除，避免预删压低 `Rows.Count`、放大差值触发整表 `Reset`）→ 选中行已死则清空选中 → 更新或新增行 → 剪掉已退出进程的折叠状态 → 重建可见序列 → 刷状态栏。无搜索时的 48 项有限预热改在首帧打点之后以 `ApplicationIdle` 优先级执行，不与真实数据首帧争用；`window.Loaded` 对已提前产出的首份快照直接调用 `ApplyLatestSnapshot`，不再多等一次 Dispatcher 回合。枚举或解析失败时不向 `SnapshotSlot` 发布快照（不顶掉槽内最后一份好数据），改由 `SampleFailed` 事件通知 UI 在状态栏显示失败码，进程列表停在上一帧不清空。
- **CPU 百分比**是占全机总容量的比例，由相邻两帧的 `UserTime + KernelTime` 差值得出。新出现的进程第一帧没有基准，值是 `-1`，显示为“—”。

## 6. 状态分层：从快照到可见行

```
ProcessSnapshot（采集线程，按采集间隔，默认 1Hz）
        │  SnapshotSlot 交接所有权
        ▼
ProcessRowTable：ProcKey → ProcessRowViewModel
        │  就地更新 CPU / 内存 / 句柄；同一个 Key 复用同一个行对象
        ▼
TreeVisibility：折叠集合 + 视图模式 + 排序 + 搜索词
        │  TreeFlattener.Flatten：建索引与 DFS 是 O(n)；同级排序最坏 O(n log n)
        ▼
Desired：FlatNode 序列（Key、Depth、HasChildren）
        │  VisibleListSync.Apply：按 Key 增量同步
        ▼
Rows（BulkObservableCollection）→ ListCollectionView → ListView 虚拟化
```

四条不变量：

1. **树状态只存在于 UI 线程。** `ProcessRowTable`、`TreeVisibility`、`TreeFlattener`、`Rows` 和各缓存都没有锁。`TreeFlattener` 的缓冲跨调用复用，不可重入。
2. **快照不负责展开状态。** 它只说明结构和数值。折叠集合存的是被用户显式折叠的节点，默认展开。
3. **`ProcKey = (Pid, CreateTime)`。** 行表、折叠集合、缓存、结束计划、待处理集合全部以它为键。
4. **可见行是派生物**，不反向修改树状态。

关键细节：

- **父子关系**：父 PID 来自快照，`TreeFlattener` 每帧重建索引。父进程比子进程晚创建，说明 PID 已被复用，子进程升为根；PID 0 永远不作为父节点。创建时间为 0 表示快照没给出，此时跳过时间比较，只按 PID 匹配。
- **PID 复用**：同一个 PID 的新进程是新的 `ProcKey`，旧行被当作已退出删除，新进程不继承旧行的选中态和折叠状态。
- **折叠剪枝**有两个时机：每帧按“进程已退出”剪，搜索期间也照剪；展平后按“当前没有子节点”剪，搜索生效时跳过这一步，否则清空搜索后折叠状态会丢。
- **折叠时的选中迁移**：折叠选中行的祖先时，选中迁到被折叠的节点，详情面板因此不清空。必须先重建可见行，再设 `SelectedRow`，否则 ListView 删除被隐藏的行时会把 TwoWay 绑定清成 null。
- **排序**：树形只排同级，父子始终相邻。默认按名称（忽略大小写），PID 和创建时间决胜；数值列的方向只作用于排序列。顺序不是实时的，只有排序列、方向或组成员变化才重排，数值每秒变化不会让行跳动。平铺模式下把 `SortDescription` 交给 `ListCollectionView`，没点列头时保持系统枚举顺序；切回树形必须清空视图排序，否则父子被打散。
- **搜索**：150ms 防抖，平铺 `FilterRow` 与树形 `MarkIncluded` 共用 `ProcessFilter` 按映像名、文件描述或 PID 子串匹配，命令行不参与。无搜索时只在首个真实数据帧后做一次 48 项有限空闲预热，搜索词真正应用且非空时把当前进程集合加入队列，后续快照只补充新进程。文件描述通过 `TreeVisibility.Rebuild` 旁传索引对齐的复用数组给树过滤，平铺则实时查 `FileDescriptionService`，两边选中集合一致；描述后台补齐后只在搜索词非空且未 Dispose 时合并刷新（树形重建 `Rows`，平铺 `View.Refresh()`），稳态展平零分配。树形下由匹配的行重建森林，父进程不匹配的行升为根，此时 `Rows` 只含匹配行，进程总数要取行表而不是 `Rows.Count`；平铺下靠 `View.Filter` 隐藏行，`Rows` 仍是全量。
- **集合同步**：`ListCollectionView` 不支持多元素 Add 通知，批量变更只能发一次 `Reset`。期望序列与当前集合的数量差超过 32，或调用方强制时，整表 `ReplaceAll`；其余走增量的插入、删除和移动。`Reset` 会让 ListView 清掉选中，重建后要把选中补回。行的 `Depth` / `HasChildren` / `IsExpanded` 在集合通知前写好，首屏容器创建时直接读取最终树状态，避免 Reset 后再触发一轮逐行布局。
- **不用 TreeView**：WPF 的 `TreeView` 虚拟化不可用，所以用扁平可见行加 ListView 虚拟化，展开和折叠只改可见行集合，不碰控件树。

## 7. 懒加载详情

采集热路径不调用 `OpenProcess`。三项行详情由两个专用服务读取；文件描述由 `FileDescriptionService` 在后台分阶段加载。无搜索时只在首个真实数据帧后预热最多 48 个候选，搜索词非空时加载当前进程集合，后续快照补充新进程（`FileDescriptionReader` 用 `PROCESS_QUERY_LIMITED_INFORMATION` 开句柄、`GetProcessTimes` 核对创建时间、`QueryFullProcessImageNameW` 取路径，再读 `FileVersionInfo.FileDescription`；句柄返回 `AccessDenied` 时仅由 `SeDebugProcessOpener` 在当前进程已持有提升管理员令牌的前提下开启一次 `SeDebugPrivilege` 并重试一次开句柄（非管理员或其他错误不碰令牌、不重试，其他流程不接入）；按 `ProcKey` 缓存上限 2048、worker 内按路径 LRU 512 去重，描述缺失或读取失败负缓存为 null）：

| 数据 | 读取者 | 原生 API | 触发 | 缓存 |
|---|---|---|---|---|
| 命令行 | `CommandLineReader` | `NtQueryInformationProcess(ProcessCommandLineInformation)` | 行进入可视区或被选中 | LRU 512；`AccessDenied` 和 `Error` 负缓存 30 秒 |
| 镜像路径 | `ProcessDetailsReader.ReadImagePath` | `QueryFullProcessImageNameW` | 行被选中 | LRU 256 |
| 用户名 | `ProcessDetailsReader.ReadUserName` | `OpenProcessToken` 加 `LookupAccountSidW` | 行被选中 | 同上 |

- `RowDetailsLoader` 是门面。`CommandLineService` 和 `ProcessDetailsService` 同构：各有一个专用后台线程（`TaskMgrLite.CommandLine`、`TaskMgrLite.Details`）和一条有界队列，用 `_pending` 集合挡住重复入队。
- 可视区的命令行扫描由 `MainWindow` 在滚动、选中、容器生成等事件后触发，同一轮布局的多次事件合并成一次，以 `ApplicationIdle` 优先级遍历已生成容器且可见的行；用户直接选中行时仍由 `RowDetailsLoader` 立即请求选中行，不等待空闲扫描。
- 读命令行前先用 `GetProcessTimes` 核对创建时间，PID 已被复用时返回 `ProcessReused`。
- 没有取消机制。进程退出或 PID 复用时通过 `Forget` 清掉它的缓存。结果回到 UI 线程之后、写缓存和回调之前，用行表判断进程是否仍存活，已经不存活就丢弃；行表只能在 UI 线程访问。
- 负缓存的 30 秒是惰性过期：没有定时器，只有该行再次被请求时才发现过期并重读。
- 命令行列因此取值不完整，不支持排序。

## 8. 结束进程与提权

```
右键菜单（MainWindow）→ MainViewModel.KillAsync(row, tree)
  → 点击时校验：行仍在行表里，且是同一个对象
  → 生成计划：单杀只有根；树杀用 TreeFlattener.TryCollectSubtreePostOrder，后代先于祖先
  → Task.Run(ProcessTerminator.KillMany)
  → KillReport → Toast
```

- **三重校验**：每个目标在 `TerminateProcess` 前打开句柄、用 `GetProcessTimes` 核对创建时间等于 `ProcKey.CreateTime`、确认进程尚未退出。`CreateTime` 为 0 时跳过时间比较，只按 PID 匹配，这是快照缺时间时的既定退化。PID 0、4 和自身在打开句柄之前就拒绝。
- **计划只是候选列表。** 它基于点击时的快照，树杀不受折叠和搜索影响；真正结束前每个目标都重新核对身份，PID 已被复用的跳过。点击之后新出生的后代不在本轮计划内。
- 树杀逐个执行，某一项失败不中断后面的。失败逐条报告原因，最多列 8 条。
- **提权不是原地重试。** 结果里有 `AccessDenied` 且当前进程尚未提权时 Toast 出现“提权重启”：把 `UiState`（搜索词、视图模式、折叠集合、排序）写到 `%TEMP%\TaskMgrLite\` 下的临时文件，用 `runas` 拉起新实例并带上 `--restore-ui=`，新实例启动时读回并删除文件。当前进程已持有管理员令牌时（`ElevationHelper.IsCurrentProcessElevated`）不再显示该按钮，Toast 文案改为“已是管理员权限，可能是系统保护进程”——PPL/系统保护的拒绝访问与普通权限不足是同一个 Win32 错误码，重启不会改变结果，避免无效的重启循环。用户在 UAC 取消视为正常。提权只影响下一次尝试，不会重放刚才的操作。`UiState` 不保存选中行和滚动位置。
- 提权的几个细节：新实例会继承当前的全部命令行参数，只替换 `--restore-ui=`，所以从 `--fake` 会话提权后仍是假数据。状态保存失败时只提权，不恢复。读回是尽力而为：版本、大小（64KB）、时限（5 分钟）、路径必须在 `%TEMP%\TaskMgrLite\` 下，任一不满足就静默回落默认状态，只在日志里留一行。

## 9. 网络端口视图（默认 2Hz，可在设置中调整）

```
NetworkViewModel.Activate()
  └─ PollLoopAsync(session, cts)                          后台 async 循环，视图激活期间才存在
       ├─ Task.Run(PortReader.ReadAll)                    线程池；TCP4 / TCP6 / UDP4 / UDP6 四张表
       ├─ new PortSnapshot(...)                           整帧交给 GC，发布后不再修改
       ├─ await Dispatcher.InvokeAsync(ApplySnapshot)     DataBind 优先级
       └─ Task.Delay(当前轮询间隔减去本轮耗时, ct)
```

- **读取**：`GetExtendedTcpTable` 和 `GetExtendedUdpTable` 两段式调用，四张表各自独立失败，按行宽和固定偏移直读。结果按协议、本地端点、远程端点、PID 稳定排序，让相邻两帧的差异最小。有行但部分表失败是 `Partial`；全部无结果时 `Error` 优先于 `AccessDenied`。
- **每帧都分配**地址和端点字符串，所以 `PortReader.ReadAll()` 只允许在视图激活期间调用，不能挂到进程采集路径上。
- **`PortKey = (Protocol, LocalEndpoint, RemoteEndpoint, Pid)`。** `State` 不在 Key 里，`LISTEN → ESTABLISHED` 只更新行属性，不触发集合变化。
- **不可变靠约定。** `PortEntry` 和 `PortKey` 是 readonly 值类型；`PortSnapshot` 暴露的数组本身可变，靠生产者构造后不再写来保证 UI 读到的内容不变，和进程快照一样（§5）。
- **单飞**：一轮读完并投递到 UI 才进入下一轮；读取超过当前轮询间隔就顺延，不排队补跑。修改间隔会重启循环并保留已有行和搜索状态。
- **过期帧丢弃**：`Deactivate` 时递增 `session`。UI 回调发现 `session` 不符、视图已失活或 `Sequence` 没有递增，就不应用。
- **Diff**（`NetworkPortListSync.Apply`）：按 `PortKey` 删除消失的行、就地更新、`Move`、`Insert`。数据不变时没有任何集合事件；只有状态变化时只有 `PropertyChanged`；**从不 `Reset`，也没有批量阈值**。Key 完全相同的重复行会合并成一行。
- **进程名**：端口表只有 owner PID。后台线程从当前端口帧收集不同 PID，每轮用 `OpenProcess + GetProcessTimes` 验证创建时间，只有缓存未命中时才调用 `QueryFullProcessImageNameW` 读取名称。缓存上限 1024 项，PID 消失或创建时间查询失败会移除旧值，名称读取失败显示 `Unknown`，不依赖 1Hz 进程快照。
- **搜索和排序**：搜索 150ms 防抖，走 `ICollectionView`。排序只改 `SortDescriptions`，不动源集合顺序；本地/远程地址列的 `SortKey` 是 `LocalPort` / `RemotePort` 数值属性，按端口数值排序而非字符串。`Deactivate` 清空行和搜索词，但保留排序。端口视图的状态不进入 `UiState`。

## 10. 性能视图（默认 1Hz，可在设置中调整）

```
PerformanceViewModel.Activate()                  导航进入时由 MainViewModel.ShowPerformance 调用（PerformanceView 可见性回调兜底，幂等）
  ├─ 清空历史；新建 MetricsCollector（自己没有线程，也没有定时器）
  └─ 专用线程 TaskMgrLite.Metrics（BelowNormal，按设置间隔，默认 1Hz）
       MetricsCollector.Sample() → MetricsSnapshot（结构体）→ 加锁写入 _latest
UI 线程 DispatcherTimer（同间隔，Background 优先级）
  读 _latest，Sequence 没有增大就丢弃 → 推入 60 点历史 → 逐点改写 PointCollection → ChartUpdated → 视图 InvalidateMeasure
```

- `Sample()` 只允许单线程调用。单项读取失败不抛异常，只清对应的 `Valid`；唯一的例外是 `Dispose` 之后调用会抛 `ObjectDisposedException`，采集循环因此整体包了 `try/catch`。
- 采样线程和 UI 定时器使用同一个自定义间隔但彼此独立，UI 可能连续两次读到同一帧，所以只在 `Sequence` 增大时才应用；修改间隔后 `MetricsSession.SetInterval` 会触发按新节拍重排。

| 指标 | 来源 |
|---|---|
| CPU 使用率 | `GetSystemTimes` 差分 |
| 物理内存、提交、系统缓存 | `GlobalMemoryStatusEx`、`GetPerformanceInfo` |
| 系统磁盘读写速率 | `NtQuerySystemInformation(SystemPerformanceInformation)` |
| 系统网络上下行速率 | `GetIfTable2` 建表，`GetIfEntry2` 逐接口取计数 |
| 内存条速度 | SMBIOS Type 17，只读一次 |
| GPU 显存与引擎占用率 | DXCore（`DxCoreGpuMonitor`） |

- **降级契约**：某一项读取失败时保留上一份有效值，并把对应的 `Valid` 清掉。界面按 `Valid` 显示“—”，折线沿用上一个点。速率类指标第一帧没有基准，无效是预期状态。代码里没有权限检查，读不到只表现为该项无效。
- **GPU 口径**：占用率取所有引擎里的**最大值**，不求和；显存按物理适配器**求和**；显存总量只在初始化时读一次。内部版本低于 19041、没有 `dxcore.dll` 或没有硬件适配器时整项不可用，只降级不抛异常。
- **构造与间隔**：`PerformanceViewModel` 构造时接收自定义间隔，`WindowLabel`（“占用率 · N 秒”）在构造时即按“间隔 × 60 点”算好；`SetInterval` 同时调整 UI 定时器和 `MetricsSession`，运行中修改立即按新节拍重排。UI 上的“占用率 · N 秒”文本绑定 `WindowLabel`。
- **历史**：6 个 `double[60]`（CPU、磁盘读、磁盘写、网络下行、网络上行、GPU），定长的滑动窗口，按采集间隔推进一次（默认 1Hz 时即每秒一次），整体左移一位。每次 `Activate` 都清空历史并新建采集器，不跨视图切换保留。
- **渲染**：XAML 里 6 个 `Polyline`，点集是构造时建好、之后逐点改写的 `PointCollection`。`Polyline` 不感知点集变化，靠 `ChartUpdated` 通知视图重新挂接并 `InvalidateMeasure`。
- **关闭**：`Deactivate` 只发送停止信号，`MetricsSession` 在自己的后台清理线程等待采集线程退出并释放资源。超时就保留资源到进程退出，避免在线程仍在运行时释放原生资源，UI 线程不因性能页切换阻塞。窗口 `Closed` 时挂的 `vm.Dispose()` 会连同 `PerformanceVM` 一起释放，窗口不再单独持有它。

## 11. 三条管线的关系

| | 进程 | 网络端口 | 性能 |
|---|---|---|---|
| 运行时机 | 常驻 | 仅视图激活期间 | 仅视图激活期间 |
| 后台 | 专用线程，默认 1Hz（可调） | 线程池加 async 循环，默认 2Hz（可调） | `PerformanceViewModel` 的专用线程，默认 1Hz（可调） |
| 帧 | `ProcessSnapshot`，池化缓冲，需要 `Release` | `PortSnapshot`，交给 GC | `MetricsSnapshot` 结构体 |
| 交接 | `SnapshotSlot` 加单飞门，`BeginInvoke(DataBind)` | `session` 和 `Sequence`，`InvokeAsync(DataBind)` | 加锁写 `_latest`，UI 定时器拉取 |
| UI 应用 | `VisibleListSync`，数量差超过 32 整表 `Reset` | `NetworkPortListSync`，从不 `Reset` | 滑动窗口历史加折线 |

- 三者只共享 `Log`、`ObservableObject` 和 UI `Dispatcher`，**没有公共的“后台循环加不可变帧”抽象**。`SnapshotSlot` 的所有权规则只适用于进程管线。
- 进程、端口和性能各自维护自己的状态。进程采集常驻，打开性能页时进程采集线程与性能采集线程同时运行（各自按设置间隔），端口 owner 缓存不访问进程行表。
- 三条管线最终都回到同一个 UI 线程。进程和端口的帧同为 `DataBind` 优先级，按入队先后处理；性能刷新是 `Background`，最低。

## 12. 约束与守卫

- **Core 类库不得引用 UI 类型**：`src/TaskMgrLite.Core/` 里不能出现 `System.Windows*`、`System.Xaml`、`TaskMgrLite.ViewModels`、`TaskMgrLite.Views`、`MainWindow`、`App`。`--selftest` 里的 `SelfTest.Architecture` 用反射检查 `typeof(ProcessCollector).Assembly`（即 `TaskMgrLite.Core.dll` 的全部类型，含 `TaskMgrLite.Interop` 命名空间）的基类、接口、字段、属性、事件、构造参数和方法签名（含泛型实参）；它只扫描 Core 类库本身，测试工程不在扫描范围内。方法体里的局部变量不在检查范围内。守卫也不覆盖 `TaskMgrLite.Diagnostics`，而它引用了 UI 类型，所以 Core 不引用 `Diagnostics/` 目前只是人工约定。
- **纯逻辑放 `src/TaskMgrLite.Core/`，UI 只做绑定、Diff 和调度。** 新增的采集、缓存、数据转换应当能在不建窗口的情况下被 `--selftest` 覆盖。
- **code-behind 只做事件接线是规范，现状有例外。** 这些强耦合逻辑仍在窗口层，但已经按职责拆到 `MainWindow.xaml.cs`、`MainWindow.Navigation.cs`、`MainWindow.ProcessActions.cs`、`MainWindow.ListInteraction.cs` 和 `MainWindow.StartupColumns.cs`，XAML handler 名和窗口字段保持同一 partial 类型。这些逻辑不在 VM 里，`--selftest` 覆盖不到。
- **假数据模式不把虚构的 PID 交给任何原生接口。** `--fake` 下 `RowDetailsLoader` 短路，`KillAsync` 返回 `NotSupported`。性能页靠 `ShowUnavailable` 置一次性闩锁拦住激活，而且必须先于宿主容器变可见调用，否则视图的可见性回调会起一个真实采集器。唯一的例外是 `--stats --fake` 下为自身资源采样做的一次真实枚举。
- **文件规模**由 `scripts/check-file-size.ps1` 强制，规则见 `CODE_STANDARDS.md`。`MainViewModel.cs` 在基线上顶格，任何净增行都会让 CI 失败，只能先抽出一块职责。
- **CI**（`.github/workflows/ci.yml`）：每次 push/PR 的必过任务 `build-test` 依次跑文件规模检查，构建 `TaskMgrLite.Core`、`TaskMgrLite` 和测试工程，再跑 `--selftest`；`diagnostics` job 中的 `--diag-perf`、`--diag-round3`、`--diag-round4`、`--diag-bench` 依赖真实硬件与计时，只在 `workflow_dispatch` 且 `run_diagnostics=true` 时手动触发。UIA 回归不在 CI 里，只在本地 `scripts/check.ps1 -Ui` 和发布脚本里跑。
- **自检用例**的唯一来源是 `tests\TaskMgrLite.Tests/SelfTest.cs` 的注册列表，按领域拆在 `SelfTest.*.cs`，文档不手写条数。性能采集的硬契约不在自检里，在 `--diag-perf` 的 `PerfDiagnostics`。

## 13. 常见改动落在哪里

| 要做的事 | 改动路径 |
|---|---|
| 进程列表加一列 | `RawProcessEntry` 加字段 → `ProcessEnumerator.TryParseInto` 解析 → `ProcessSample` 加字段 → `ProcessCollector.CollectOnce` 透传 → `ProcessRowViewModel` 加属性 → `ProcessRowTable.UpdateRows` 写入 → XAML 加列（现有次要列都走 `DisplayMemberBinding` + `OnProcessCellTextLoaded` 后处理；新增列若也想延迟到首帧后显示，要放进 `MainWindow.StartupColumns.cs` 的暂存/补回逻辑）。要可排序，再在 `UpdateRows` 里填 `NodeOrderValues`，并改 `SiblingComparer` 和 `SortState` |
| 性能页加一个指标 | 新建 Reader（参考 `SystemDiskReader`）→ `MetricsSnapshot` 加字段和对应的 `Valid` → `MetricsCollector.Sample` 读取 → `PerformanceViewModel` 加历史数组和点集 → `PerformanceView.xaml` 加 `Polyline`。XAML 里的 `Polyline` 没有点集绑定，必须在 `PerformanceView.AttachPoints` 里挂上，否则折线是空白的。Reader 若是 `IDisposable`，要加进 `MetricsCollector.Dispose` |
| 端口表加字段 | `PortNative` 只给行宽，字段偏移是 `PortReader` 读行代码里的字面量，两者必须一起改。`PortKey` 只放稳定的身份字段，状态类的字段不进 `PortKey`，否则每帧变成删除再插入 |
| 加一个后台数据视图 | 照端口视图：`Views/` 加 `UserControl`，VM 提供 `Activate` / `Deactivate`，帧带回 UI 线程时丢弃过期帧，`MainWindow` 加导航项和宿主容器 |
| 加纯逻辑 | 放 `src/TaskMgrLite.Core/`，在 `tests\TaskMgrLite.Tests` 对应领域的 `SelfTest.*.cs` 注册用例 |
| 改采集、树或快照所有权 | 先看 §5、§6 的不变量。树和快照所有权有 `SelfTest.Tree*.cs`、`SelfTest.Snapshot.cs` 的用例；快照槽所有权、失败不覆盖好快照、枚举失败节流、采集线程 Dispose 与间隔钳制已有自检，但节拍/单飞/背压的完整分支仍未覆盖 |

## 14. 已知限制与演进方向

前两条的原文见 [BACKLOG.md](../BACKLOG.md)，最后一条见 README 的“已知限制”，中间几条是本文补充的观察。

- `VisibleListSync` 的增量路径最坏 O(n²)，但《BACKLOG.md》2026-12-06 用 `--diag-bench` 实测 5000 节点全乱序 200 次 p99≈15.3ms、每次 ≈0.1KB，已决定不重构；若未来规模显著扩大再评估 key→index 字典加最小移动等方案。
- 键盘导航已有 Left / Right 折叠展开、Home / End、PageUp / PageDown、首字母 type-ahead（`Core/ListNavigation.cs`、`Core/TypeAheadMatcher.cs`、`Views/ProcessListKeyboardNavigation.cs`）；缺少的只剩完整 UIA 客户端语义，2026-12-06 已标记 Won't Fix（见 BACKLOG）。约束是不回到 `TreeView`，不为每行创建重量级的 Peer。
- 三条管线各自实现，没有公共抽象。统一它们会打破现在的解耦，需要单独评估。
- 原生偏移断言已覆盖磁盘字段和端口行结构的关键合成布局。`SelfTest.Disk` 验证 `ReadOffset` / `WriteOffset`，`SelfTest.Ports` 验证 TCP4/TCP6/UDP4/UDP6 以及截断表拒绝，真机字段校验仍由 `--diag-perf` 负责。
- `SearchScrollDiagnostics` 直接访问 `window.ProcessList` 和 VM 的公开成员。改 XAML 元素名或 VM 成员会连带打断 `--diag-search*`。
- 窗口层的编排逻辑仍主要靠 UI 回归脚本覆盖，代码文件已拆分以控制职责和文件规模。
- 同级排序不实时、树杀只覆盖点击时的快照、端口表本身只有 owner PID（名称靠每轮核验创建时间反查），这些是已接受的取舍。

## 15. 延伸阅读

- **设计文档索引**：[design/README.md](design/README.md)。其中 `design-refactor.md` 与 `design-network-view.md` 是 2026-11-25/26 的历史记录（文件头已标注），自检条数、性能数字、接口草案和部分路径已过期，当前实现以本文、源码和 README 为准；现行架构没有独立的 design 文档，§5–§10 是唯一的状态描述。
- **历史决策**：`docs/design/archive/` 下的 `design-round0.md`（数据源选型、线程模型、最初的风险判断）和 `design-round2.md`（状态分层）最值得读。归档文档不再代表当前实现。
- **选型记录**：[perf-api-selection.md](perf-api-selection.md)。GPU 部分已被 DXCore 实现取代，文件头有标注。
- **规范与流程**：[CODE_STANDARDS.md](CODE_STANDARDS.md)、[COMMIT_CONVENTION.md](COMMIT_CONVENTION.md)。
- 性能视图目前没有设计文档，本文 §10 是唯一的状态描述。
