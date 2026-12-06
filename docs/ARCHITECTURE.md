# 架构说明

本文描述当前代码的结构：模块划分、数据流、线程模型和约束，对应 2026-12-05 的代码。设计取舍的来龙去脉在 `docs/design/`（索引见 [design/README.md](design/README.md)），用法和命令行参数在 [README.md](../README.md)，文件规模与拆分规则在 [CODE_STANDARDS.md](CODE_STANDARDS.md)。这些内容本文只引用，不复制。

## 1. 总览

TaskMgrLite 的核心采集路径（进程、网络端口、性能视图）零 NuGet 依赖；可选的 CPU 深度传感器模块（设置页开关，默认关闭）单独放在 `TaskMgrLite.Sensors`，引用 `LibreHardwareMonitorLib`，详见 §16。主体由 `TaskMgrLite`（WPF 应用）、`TaskMgrLite.Core`（纯逻辑类库）、`TaskMgrLite.Sensors`（可选传感器封装）和 `tests\TaskMgrLite.Tests`（自检与诊断 runner）四个工程组成，解决方案为 `TaskMgrLite.sln`。结构上是**分层 MVVM 加三条互不共享的采集管线，外加一个独立生命周期的可选传感器模块**：

```
MainWindow（外壳：左侧导航、分区切换、右键菜单、Toast、DWM 外观）
├─ 进程视图（MainWindow.xaml，常驻）
│    MainViewModel ─ ProcessRowTable ─ TreeVisibility ─ VisibleListSync ─ Rows
│        ▲ 池化快照，SnapshotSlot 交接所有权
│    ProcessCollector（专用线程，1Hz）
│    RowDetailsLoader ─ CommandLineService / ProcessDetailsService（各一个 worker 线程，按需）
├─ 网络端口视图（Views/NetworkView，激活期间才轮询）
│    NetworkViewModel ─ NetworkPortListSync
│        ▲ PortSnapshot，发布后不再修改
│    PortReader.ReadAll（线程池，2Hz）
└─ 性能视图（Views/PerformanceView，激活期间才采集）
     PerformanceViewModel（拥有采集线程，1Hz；60 点历史 + Polyline）
         ▲ MetricsSnapshot 结构体，UI 定时器拉取
     MetricsCollector（被动采集器，没有线程）─ DxCoreGpuMonitor / SystemDiskReader / NetworkThroughputReader
```

- **分层方向**：`App` / `MainWindow` → `Views` → `ViewModels` → `Core` → `Interop` → Win32 / ntdll。外层可以引用内层，`Core/` 不得出现任何 UI 类型（见 §12）。`Diagnostics/` 是横切的一层，不在这条链上（见 §2）。
- **线程**：后台只产出帧或读取结果，集合变更和状态修改全部在 UI 线程。进程和性能各有一个专用线程；端口是线程池上的单飞 async 循环；懒加载和结束进程各走自己的后台线程或 `Task.Run`。
- **身份**：进程视图里跨帧引用进程一律用 `ProcKey = (Pid, CreateTime)`，不用裸 PID。端口管线是例外，它的 Key 里只有 PID（§9）。
- **构造**：没有 DI 容器，对象图全部手动 `new`；CI 按 `TaskMgrLite.Core` → `TaskMgrLite.Sensors` → `TaskMgrLite` → `tests\TaskMgrLite.Tests` 的顺序构建，测试工程通过 `ProjectReference` 间接引用 Core 类库。

## 2. 目录与职责

| 位置 | 职责 | 主要类型 |
|---|---|---|
| `App.xaml(.cs)` | 入口：解析参数、初始化日志、按运行模式分流、构造 VM 和主窗口 | `App` |
| `MainWindow.xaml(.cs)` | 外壳与进程视图：导航、分区切换、列头排序、右键菜单、Toast、DWM 外观 | `MainWindow` |
| `Views/` | 网络端口、性能两个 `UserControl`，以及共用的列头排序键 | `NetworkView`、`PerformanceView`、`SortHeaderInfo` |
| `ViewModels/` | UI 线程上的编排与状态 | 见下表 |
| `src/TaskMgrLite.Core/` | 纯逻辑与原生数据读取的类库工程，不引用 UI 类型，可脱离窗口运行；`Interop/` 也在这里 | 见下表 |
| `Core/`（应用内） | 只剩 `ElevationHelper`：需要以新参数重启应用，属于应用生命周期 | `ElevationHelper` |
| `src/TaskMgrLite.Core/Interop/` | P/Invoke 声明、结构体和偏移常量（`internal`） | `NativeMethods`、`PortNative`、`MetricsNative`、`DxCoreNative` |
| `src/TaskMgrLite.Sensors/` | 可选：封装 LibreHardwareMonitorLib，独立后台线程读 CPU 温度/功耗，驱动缺失/未提权时降级而不崩溃 | `LhmSensorService`、`SensorState`、`CpuSensorSnapshot` |
| `Diagnostics/` | 启动打点；搜索滚动的真实窗口回归。横切的一层：可以引用 `ViewModels`，反过来只有 `StartupProbe` 的静态打点被 `MainViewModel` 调用 | `StartupProbe`、`SearchScrollDiagnostics` |
| `Themes/`、`Converters/` | 暗色样式与共享的 `SortHeaderTemplate`；排序箭头转换器 | `SortArrowConverter`、`NullOrEmptyToVisibilityConverter` |

| 层 | 领域 | 类型 |
|---|---|---|
| `ViewModels/` | 进程视图 | `MainViewModel`、`ProcessRowTable`、`ProcessRowViewModel` |
| | 懒加载 | `RowDetailsLoader`、`CommandLineService`、`ProcessDetailsService` |
| | 网络端口 | `NetworkViewModel`、`NetworkPortListSync`、`NetworkPortRowViewModel` |
| | 性能 | `PerformanceViewModel` |
| | 设置与 CPU 传感器 | `SettingsViewModel`、`CpuSensorViewModel` |
| | 基础设施 | `ObservableObject`、`RelayCommand`、`BulkObservableCollection`、`FakeProcessData` |
| `Core/` | 进程采集 | `ProcessCollector`、`ProcessEnumerator`、`ProcessSnapshot`、`SnapshotSlot`、`ProcKey` |
| | 树与可见行 | `TreeVisibility`、`TreeFlattener`、`SiblingComparer`、`SiblingLayout`、`CollapseState`、`TreeSelection`、`VisibleListSync`、`SortState`、`NodeOrderValues`、`TreeOrderOptions`、`ProcessFilter`、`ProcessViewMode` |
| | 懒加载读取 | `CommandLineReader`、`CommandLineCache`、`LruCache`、`ProcessDetailsReader` |
| | 结束进程与提权 | `ProcessTerminator`、`ElevationHelper`、`ExplorerLauncher`、`UiState`、`UiStateStore` |
| | 端口 | `PortReader`、`PortSnapshot`、`PortEntry`、`PortKey`、`PortQueryResult` |
| | 性能 | `MetricsCollector`、`DxCoreGpuMonitor`、`SystemDiskReader`、`NetworkThroughputReader`、`MemorySpeedReader` |
| | 日志、文案与自检 | `Log`、`ProcessStatusText`、`ProcessTime`、`ProcessStatsReporter`、`SelfMetrics`、`SelfTest*.cs`、`PerfDiagnostics`、`Round3Diagnostics`、`Round4Diagnostics` |

`ProcessRowTable` 属于 `ViewModels/` 而不是 `Core/`：它持有行对象，而 `Core/` 不能引用 `ViewModels/`。树和可见行的纯计算因此全部放在 `Core/`，通过 `ProcKey`、`NodeRef` 和 `NodeOrderValues` 与行表交接。

仓库根下是 `TaskMgrLite.sln`，另有 `scripts/`（构建、检查、发布、UIA 回归）、`tools/ShellMcp`（独立的最小 stdio MCP server）和 `docs/`。`artifacts/`、`traces/` 是测试证据，不是源码。

## 3. 启动与运行模式

```
Log.Initialize
→ 按参数恢复 UiState（--restore-ui= 读回指定文件；--diag-search-restore 先写一份固定的种子状态再读回）
→ StartupProbe.Begin
→ new MainViewModel(useRealData, stats, probeExit, restore)
→ new MainWindow { DataContext = vm }
→ window.Closed 挂 vm.Dispose；window.Loaded 挂 vm.Start()
→ StartupProbe.Attach(window)
→ window.Show()
```

- 命令行参数表见 README。`--restore-ui=<路径>` 不在那张表里：它是内部参数，由提权重启生成（§8）。按是否建窗口分三类：

| 模式 | 窗口 | 退出码 |
|---|---|---|
| `--selftest`、`--diag-round3`、`--diag-round4`、`--diag-perf` | 不建 | 失败用例数；自检套件自身抛异常为 99 |
| `--diag-search`、`--diag-search-restore`、`--diag-search-empty` | 建，跑完即退 | 0 或 1 |
| 默认、`--fake`、`--stats`、`--probe-exit` | 建 | 0 |

- 启动耗时里的首帧由两半拼成：`StartupProbe.Attach` 订阅渲染回调，首个快照应用时 `MarkDataReady` 打点。去掉任何一半都能编译通过，但 `scripts/check.ps1` 的启动步骤会失败。
- **日志**（`Core/Log.cs`）没有级别，靠 `[boot]`、`[collector]`、`[enum]` 这类标签区分。写到 `%TEMP%\TaskMgrLite\run.log` 和 exe 目录下的 `logs\run.log`，指定模式下同时附加控制台。文件每次启动清空，退出或致命异常时才 Flush，进程被强杀会丢最后几行。

## 4. 外壳与分区切换

- 左侧导航是三个 `RadioButton`（进程、网络端口、性能），右侧三个宿主容器并列，靠改 `Visibility` 切换。
- `MainSection` 枚举只有 `Processes` 和 `Network`。性能页不在枚举里，`PerformanceViewModel` 也不经过 `MainViewModel`，由 `MainWindow` 懒创建并持有。
- 切走即停：切到进程或网络时先停性能采集；切到性能时先让 `MainViewModel` 回到进程分区，停掉端口轮询，再激活性能页。进程采集不受分区影响，始终常驻（§11）。
- 停在性能页时，VM 的状态仍是 `Processes`，`IsProcessView` 为真。不要在 VM 里用 `IsProcessView` 推断当前可见的分区，可见性只由 `MainWindow` 里三个宿主容器的 `Visibility` 决定。
- 没有单实例限制，也没有 app.manifest。提权不在启动时声明，而是失败后的“提权重启”（§8）。

## 5. 进程采集管线（1Hz）

```
采集线程 TaskMgrLite.Collector（专用 Thread，BelowNormal）
  NtQuerySystemInformation(SystemProcessInformation)
  → ProcessEnumerator 按 x64 / ARM64 固定偏移直读 → ProcessSample[]（池化缓冲）
  → ProcessSnapshot → SnapshotSlot.Publish（覆盖并释放旧快照）→ SnapshotReady 事件
UI 线程
  OnSnapshotReady：_uiPending 单飞门 → Dispatcher.BeginInvoke(DataBind, PullSnapshot)
  PullSnapshot：Take 拿走所有权 → ApplySnapshot → finally Release
```

- **节拍**：`Stopwatch` 按绝对时刻累加，采集耗时不累积漂移。等待切成最多 500ms 的片，以便及时响应停止和手动刷新；落后超过 2 秒就重新对齐，不补跑。
- **解析**：缓冲从 1MiB 起，不够就翻倍，上限 64MiB，增长时先分配新的再释放旧的。稳态下几乎没有托管分配，只有新进程的进程名需要物化成 string 并缓存。畸形缓冲只允许停止或清零，不抛异常。
- **快照**：`ProcessSnapshot` 持有的是池化数组，有效区间是 `[0, Count)`，只在未 `Release` 期间有效。**不可变靠的是所有权约定，不是数据结构。**
- **所有权**（`Core/SnapshotSlot.cs`）：
  1. 快照在槽里时，任何人都不能直接 `Release()`，否则池会复用缓冲，槽里留下悬空引用。
  2. `Take()` 之后所有权归 UI，UI 必须释放，写在 `PullSnapshot` 的 `finally` 里。
  3. UI 不接管时只能走 `DiscardLatest()`，例如 `BeginInvoke` 失败。
- **背压**：槽位覆盖式只留最新一帧；`_uiPending` 保证 UI 线程最多挂一个待处理的拉取；连续的手动刷新合并成一次。
- **`ApplySnapshot` 的固定顺序**：行表标记存活 → 网络视图可见时重建 PID 到名称的映射 → 删除死行并清掉它的懒加载缓存 → 选中行已死则清空选中 → 更新或新增行 → 剪掉已退出进程的折叠状态 → 重建可见序列 → 刷状态栏。枚举失败时发布 `ProcessSnapshot.Empty`，界面停在上一帧，不清空列表。
- **CPU 百分比**是占全机总容量的比例，由相邻两帧的 `UserTime + KernelTime` 差值得出。新出现的进程第一帧没有基准，值是 `-1`，显示为“—”。

## 6. 状态分层：从快照到可见行

```
ProcessSnapshot（采集线程，1Hz）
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
- **搜索**：150ms 防抖，按进程名或 PID 子串匹配，命令行不参与。树形下由匹配的行重建森林，父进程不匹配的行升为根，此时 `Rows` 只含匹配行，进程总数要取行表而不是 `Rows.Count`；平铺下靠 `View.Filter` 隐藏行，`Rows` 仍是全量。
- **集合同步**：`ListCollectionView` 不支持多元素 Add 通知，批量变更只能发一次 `Reset`。期望序列与当前集合的数量差超过 32，或调用方强制时，整表 `ReplaceAll`；其余走增量的插入、删除和移动。`Reset` 会让 ListView 清掉选中，重建后要把选中补回。
- **不用 TreeView**：WPF 的 `TreeView` 虚拟化不可用，所以用扁平可见行加 ListView 虚拟化，展开和折叠只改可见行集合，不碰控件树。

## 7. 懒加载详情

采集热路径不调用 `OpenProcess`。三项详情由两个专用服务读取：

| 数据 | 读取者 | 原生 API | 触发 | 缓存 |
|---|---|---|---|---|
| 命令行 | `CommandLineReader` | `NtQueryInformationProcess(ProcessCommandLineInformation)` | 行进入可视区或被选中 | LRU 512；`AccessDenied` 和 `Error` 负缓存 30 秒 |
| 镜像路径 | `ProcessDetailsReader.ReadImagePath` | `QueryFullProcessImageNameW` | 行被选中 | LRU 256 |
| 用户名 | `ProcessDetailsReader.ReadUserName` | `OpenProcessToken` 加 `LookupAccountSidW` | 行被选中 | 同上 |

- `RowDetailsLoader` 是门面。`CommandLineService` 和 `ProcessDetailsService` 同构：各有一个专用后台线程（`TaskMgrLite.CommandLine`、`TaskMgrLite.Details`）和一条有界队列，用 `_pending` 集合挡住重复入队。
- 可视区的命令行扫描由 `MainWindow` 在滚动、选中、容器生成等事件后触发，同一轮布局的多次事件合并成一次，只遍历已生成容器且可见的行。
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
- **提权不是原地重试。** 结果里有 `AccessDenied` 时 Toast 出现“提权重启”：把 `UiState`（搜索词、视图模式、折叠集合、排序）写到 `%TEMP%\TaskMgrLite\` 下的临时文件，用 `runas` 拉起新实例并带上 `--restore-ui=`，新实例启动时读回并删除文件。用户在 UAC 取消视为正常。提权只影响下一次尝试，不会重放刚才的操作。`UiState` 不保存选中行和滚动位置。
- 提权的几个细节：新实例会继承当前的全部命令行参数，只替换 `--restore-ui=`，所以从 `--fake` 会话提权后仍是假数据。状态保存失败时只提权，不恢复。读回是尽力而为：版本、大小（64KB）、时限（5 分钟）、路径必须在 `%TEMP%\TaskMgrLite\` 下，任一不满足就静默回落默认状态，只在日志里留一行。

## 9. 网络端口视图（2Hz）

```
NetworkViewModel.Activate()
  └─ PollLoopAsync(session, cts)                          后台 async 循环，视图激活期间才存在
       ├─ Task.Run(PortReader.ReadAll)                    线程池；TCP4 / TCP6 / UDP4 / UDP6 四张表
       ├─ new PortSnapshot(...)                           整帧交给 GC，发布后不再修改
       ├─ await Dispatcher.InvokeAsync(ApplySnapshot)     DataBind 优先级
       └─ Task.Delay(500ms 减去本轮耗时, ct)
```

- **读取**：`GetExtendedTcpTable` 和 `GetExtendedUdpTable` 两段式调用，四张表各自独立失败，按行宽和固定偏移直读。结果按协议、本地端点、远程端点、PID 稳定排序，让相邻两帧的差异最小。有行但部分表失败是 `Partial`；全部无结果时 `Error` 优先于 `AccessDenied`。
- **每帧都分配**地址和端点字符串，所以 `PortReader.ReadAll()` 只允许在视图激活期间调用，不能挂到 1Hz 进程路径上。
- **`PortKey = (Protocol, LocalEndpoint, RemoteEndpoint, Pid)`。** `State` 不在 Key 里，`LISTEN → ESTABLISHED` 只更新行属性，不触发集合变化。
- **不可变靠约定。** `PortEntry` 和 `PortKey` 是 readonly 值类型；`PortSnapshot` 暴露的数组本身可变，靠生产者构造后不再写来保证 UI 读到的内容不变，和进程快照一样（§5）。
- **单飞**：一轮读完并投递到 UI 才进入下一轮；读取超过 500ms 就顺延，不排队补跑。
- **过期帧丢弃**：`Deactivate` 时递增 `session`。UI 回调发现 `session` 不符、视图已失活或 `Sequence` 没有递增，就不应用。
- **Diff**（`NetworkPortListSync.Apply`）：按 `PortKey` 删除消失的行、就地更新、`Move`、`Insert`。数据不变时没有任何集合事件；只有状态变化时只有 `PropertyChanged`；**从不 `Reset`，也没有批量阈值**。Key 完全相同的重复行会合并成一行。
- **进程名**：端口表只有 PID。`ApplySnapshot` 在 UI 线程调用 `MainViewModel` 提供的委托，按裸 PID 查进程名，映射来自进程视图当前的行表或快照，查不到显示 `Unknown`。PID 复用期间名字可能短暂错位。
- **搜索和排序**：搜索 150ms 防抖，走 `ICollectionView`。排序只改 `SortDescriptions`，不动源集合顺序；端点列按字符串排序，不是端口数值。`Deactivate` 清空行和搜索词，但保留排序。端口视图的状态不进入 `UiState`。

## 10. 性能视图（1Hz）

```
PerformanceViewModel.Activate()                  导航进入时由 MainWindow 调用
  ├─ 清空历史；新建 MetricsCollector（自己没有线程，也没有定时器）
  └─ 专用线程 TaskMgrLite.Metrics（BelowNormal，1Hz）
       MetricsCollector.Sample() → MetricsSnapshot（结构体）→ 加锁写入 _latest
UI 线程 DispatcherTimer（1Hz，Background 优先级）
  读 _latest，Sequence 没有增大就丢弃 → 推入 60 点历史 → 逐点改写 PointCollection → ChartUpdated → 视图 InvalidateMeasure
```

- `Sample()` 只允许单线程调用。单项读取失败不抛异常，只清对应的 `Valid`；唯一的例外是 `Dispose` 之后调用会抛 `ObjectDisposedException`，采集循环因此整体包了 `try/catch`。
- 采样线程和 UI 定时器都是 1Hz 但彼此独立，UI 可能连续两次读到同一帧，所以只在 `Sequence` 增大时才应用。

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
- **历史**：6 个 `double[60]`（CPU、磁盘读、磁盘写、网络下行、网络上行、GPU），定长的滑动窗口，每秒推进一次，整体左移一位。每次 `Activate` 都清空历史并新建采集器，不跨视图切换保留。
- **渲染**：XAML 里 6 个 `Polyline`，点集是构造时建好、之后逐点改写的 `PointCollection`。`Polyline` 不感知点集变化，靠 `ChartUpdated` 通知视图重新挂接并 `InvalidateMeasure`。
- **关闭**：`Deactivate` 等采集线程最多 2 秒，超时就不再释放它的原生资源。宁可泄漏，也不在线程还在跑时释放；代价是切走性能页时 UI 线程最多可能卡 2 秒。进程采集线程的 `Dispose` 是同一策略。

## 11. 三条管线的关系

| | 进程 | 网络端口 | 性能 |
|---|---|---|---|
| 运行时机 | 常驻 | 仅视图激活期间 | 仅视图激活期间 |
| 后台 | 专用线程，1Hz | 线程池加 async 循环，2Hz | `PerformanceViewModel` 的专用线程，1Hz |
| 帧 | `ProcessSnapshot`，池化缓冲，需要 `Release` | `PortSnapshot`，交给 GC | `MetricsSnapshot` 结构体 |
| 交接 | `SnapshotSlot` 加单飞门，`BeginInvoke(DataBind)` | `session` 和 `Sequence`，`InvokeAsync(DataBind)` | 加锁写 `_latest`，UI 定时器拉取 |
| UI 应用 | `VisibleListSync`，数量差超过 32 整表 `Reset` | `NetworkPortListSync`，从不 `Reset` | 滑动窗口历史加折线 |

- 三者只共享 `Log`、`ObservableObject` 和 UI `Dispatcher`，**没有公共的“后台循环加不可变帧”抽象**。`SnapshotSlot` 的所有权规则只适用于进程管线。
- 唯一的共享状态是 PID 到进程名的映射。进程采集常驻，打开性能页时有两个 1Hz 线程同时运行。
- 三条管线最终都回到同一个 UI 线程。进程和端口的帧同为 `DataBind` 优先级，按入队先后处理；性能刷新是 `Background`，最低。

## 12. 约束与守卫

- **Core 类库不得引用 UI 类型**：`src/TaskMgrLite.Core/` 里不能出现 `System.Windows*`、`System.Xaml`、`TaskMgrLite.ViewModels`、`TaskMgrLite.Views`、`MainWindow`、`App`。`--selftest` 里的 `SelfTest.Architecture` 用反射检查 `TaskMgrLite.Core.*` 类型的基类、接口、字段、属性、事件、构造参数和方法签名（含泛型实参），`SelfTest*` 自身豁免；它目前只扫描测试程序集，Core 类库程序集还没接进反射扫描，暂时靠人工约定。方法体里的局部变量不在检查范围内。守卫也不覆盖 `TaskMgrLite.Diagnostics`，而它引用了 UI 类型，所以 Core 不引用 `Diagnostics/` 目前只是人工约定。
- **纯逻辑放 `src/TaskMgrLite.Core/`，UI 只做绑定、Diff 和调度。** 新增的采集、缓存、数据转换应当能在不建窗口的情况下被 `--selftest` 覆盖。
- **code-behind 只做事件接线是规范，现状有例外。** `MainWindow.xaml.cs` 还承载了分区切换、结束进程的 Toast 编排、剪贴板和 Explorer 调用、列头排序键解析、可视区命令行扫描、搜索后滚回顶部、提权成功后退出当前实例、树形的 Left / Right 键盘、DWM 外观。这些逻辑不在 VM 里，`--selftest` 覆盖不到。
- **假数据模式不把虚构的 PID 交给任何原生接口。** `--fake` 下 `RowDetailsLoader` 短路，`KillAsync` 返回 `NotSupported`。性能页靠 `ShowUnavailable` 置一次性闩锁拦住激活，而且必须先于宿主容器变可见调用，否则视图的可见性回调会起一个真实采集器。唯一的例外是 `--stats --fake` 下为自身资源采样做的一次真实枚举。
- **文件规模**由 `scripts/check-file-size.ps1` 强制，规则见 `CODE_STANDARDS.md`。`MainViewModel.cs` 在基线上顶格，任何净增行都会让 CI 失败，只能先抽出一块职责。
- **CI**（`.github/workflows/ci.yml`）依次跑文件规模检查，构建 `TaskMgrLite.Core`、`TaskMgrLite` 和测试工程，再跑 `--selftest`、`--diag-perf`、`--diag-round3`、`--diag-round4`。UIA 回归不在 CI 里，只在本地 `scripts/check.ps1 -Ui` 和发布脚本里跑。
- **自检用例**的唯一来源是 `tests\TaskMgrLite.Tests/SelfTest.cs` 的注册列表，按领域拆在 `SelfTest.*.cs`，文档不手写条数。性能采集的硬契约不在自检里，在 `--diag-perf` 的 `PerfDiagnostics`。

## 13. 常见改动落在哪里

| 要做的事 | 改动路径 |
|---|---|
| 进程列表加一列 | `RawProcessEntry` 加字段 → `ProcessEnumerator.ParseInto` 解析 → `ProcessSample` 加字段 → `ProcessCollector.CollectOnce` 透传 → `ProcessRowViewModel` 加属性 → `ProcessRowTable.UpdateRows` 写入 → XAML 加列。要可排序，再在 `UpdateRows` 里填 `NodeOrderValues`，并改 `SiblingComparer` 和 `SortState` |
| 性能页加一个指标 | 新建 Reader（参考 `SystemDiskReader`）→ `MetricsSnapshot` 加字段和对应的 `Valid` → `MetricsCollector.Sample` 读取 → `PerformanceViewModel` 加历史数组和点集 → `PerformanceView.xaml` 加 `Polyline`。XAML 里的 `Polyline` 没有点集绑定，必须在 `PerformanceView.AttachPoints` 里挂上，否则折线是空白的。Reader 若是 `IDisposable`，要加进 `MetricsCollector.Dispose` |
| 端口表加字段 | `PortNative` 只给行宽，字段偏移是 `PortReader` 读行代码里的字面量，两者必须一起改。`PortKey` 只放稳定的身份字段，状态类的字段不进 `PortKey`，否则每帧变成删除再插入 |
| 加一个后台数据视图 | 照端口视图：`Views/` 加 `UserControl`，VM 提供 `Activate` / `Deactivate`，帧带回 UI 线程时丢弃过期帧，`MainWindow` 加导航项和宿主容器 |
| 加纯逻辑 | 放 `src/TaskMgrLite.Core/`，在 `tests\TaskMgrLite.Tests` 对应领域的 `SelfTest.*.cs` 注册用例 |
| 改采集、树或快照所有权 | 先看 §5、§6 的不变量。树和快照所有权有 `SelfTest.Tree*.cs`、`SelfTest.Snapshot.cs` 的用例；采集节拍、单飞和背压没有任何自检 |

## 14. 已知限制与演进方向

前两条的原文见 [BACKLOG.md](../BACKLOG.md)，最后一条见 README 的“已知限制”，中间几条是本文补充的观察。

- `VisibleListSync` 的增量路径最坏 O(n²)。BACKLOG 建议先做 5000 行的合成基准，再决定是否重构；候选方案是 key 到下标的字典加最小移动、等量的大规模重排也走一次 `Reset`、分片集合。
- 键盘导航：树形已有 Left / Right 折叠和展开，扁平只有默认的上下键；两者都缺 Home、End、type-ahead 和完整的 UIA 语义。约束是不回到 `TreeView`，不为每行创建重量级的 Peer。
- 三条管线各自实现，没有公共抽象。统一它们会打破现在的解耦，需要单独评估。
- 原生偏移断言不完整。`PerfDiagnostics` 的布局断言覆盖了 `MetricsNative` 的结构体和 `MIB_IF_ROW2` 的部分偏移，但 `SYSTEM_PERFORMANCE_INFORMATION` 的磁盘字段和端口行结构的偏移没有自检，改这些结构时最容易悄悄坏掉。
- `SearchScrollDiagnostics` 直接访问 `window.ProcessList` 和 VM 的公开成员。改 XAML 元素名或 VM 成员会连带打断 `--diag-search*`。
- `MainWindow.xaml.cs` 承载的编排逻辑不在自检覆盖内（§12）。
- 同级排序不实时、树杀只覆盖点击时的快照、端口表只有 PID，这些是已接受的取舍。

## 15. 延伸阅读

- **现行设计**：[design/README.md](design/README.md) 是索引。[design-refactor.md](design/design-refactor.md) 记录快照所有权、批量 Reset、越界解析这几处修复的由来。[design-network-view.md](design/design-network-view.md) 的第 2.2 节、第 3 节（轮询结构）、第 4 节（Diff）和第 7 节仍与代码一致；开头的状态数字和第 8 节已过期；第 2.1 节的公开 API、第 5 节的名称反查、第 6 节的接口代码写的是当时已实现、随后被删除或改名的版本，与现状不符。
- **历史决策**：`docs/design/archive/` 下的 `design-round0.md`（数据源选型、线程模型、最初的风险判断）和 `design-round2.md`（状态分层）最值得读。归档文档不再代表当前实现。
- **选型记录**：[perf-api-selection.md](perf-api-selection.md)。GPU 部分已被 DXCore 实现取代，文件头有标注。
- **规范与流程**：[CODE_STANDARDS.md](CODE_STANDARDS.md)、[COMMIT_CONVENTION.md](COMMIT_CONVENTION.md)。
- 性能视图目前没有设计文档，本文 §10 是唯一的状态描述。

## 16. CPU 深度传感器模块（可选，§1 提及）

- **动机与隔离原则**：主采集路径（进程、网络端口、性能视图的原生指标）必须保持零 NuGet 依赖和稳态零分配，这是产品的硬承诺。CPU 温度/封装功耗需要 LibreHardwareMonitorLib（LHM，0.9.6，MPL-2.0 许可，见根目录 `THIRD-PARTY-NOTICES-SENSORS.txt`），这是唯一的例外，所以把它整个隔离到独立工程 `TaskMgrLite.Sensors`（§2），`TaskMgrLite.Core` 和三条主管线不引用它，也不知道它存在。
- **驱动**：LHM 0.9.6 的硬件访问走 PawnIO 驱动（见 pawnio.eu）。驱动不随安装包静默安装：设置页提供"安装驱动"按钮，跳转官方下载页，由用户手动确认安装（含系统 UAC 提示）。
- **权限**：读取 MSR 需要管理员权限。`SettingsViewModel` 构造时用 `ElevationHelper.IsCurrentProcessElevated()` 判定一次；未提权时直接拦截开关，不调用 LHM 的 `Open()`，横幅显示"以管理员身份重启"按钮。该按钮通过 `SettingsViewModel.ElevatedRestartRequested` 事件转发给 `MainWindow`，复用结束进程 Toast 已有的同一条提权重启路径（`ElevationHelper.TryRestartElevated` + `MainViewModel.CaptureUiState()`），不是第二套实现。
- **生命周期**（`LhmSensorService`）：
  ```
  Activate()（UI 线程，只起线程，不碰 LHM）
    → 后台线程 TaskMgrLite.LhmSensor（BelowNormal）
         new Computer().Open()（可能有数秒 CPU 峰值；需要驱动）
         → 按 generation token 校验：仍是当前这一代才发布状态/接管 Computer
         → 循环 Update() 轮询，结果写入 _latest（加锁）
  Deactivate()（UI 线程）
    → 递增 generation、置位停止信号、Join(2000)
    → Join 成功才 Close()；超时宁可泄漏也不在线程可能仍占用时释放
  ```
  generation token 的作用：避免 `Deactivate()` 因 `Join` 超时放弃后，仍在 `Open()` 中的旧线程稍后返回时把已经复位的 `Idle` 状态覆盖回 `Running`，留下一个没有工作线程维护的"幽灵" `Computer` 实例（此前的表现是必须重启整个程序才能恢复；现在重新开关一次即可）。
- **驱动缺失判定**：以 LHM 的 `PawnIo.IsInstalled` 为主判定（0.9.6 在驱动缺失时不保证抛异常，MSR 可能静默读回全 0），`LooksLikeMissingDriver` 只作为 `Open()` 异常路径的兜底。轮询侧还会丢弃 0/负数/超物理上限的温度与功耗，避免把驱动缺失读成“0W”。异常类型/消息匹配未在真实驱动缺失环境逐一验证，接入后如发现误判需要回来修正这个判断，而不是改状态机。
- **UI 接入**：`CpuSensorViewModel` 只做线程编组（LHM 事件在后台线程触发，`Dispatcher.BeginInvoke` 搬回 UI 线程），`PerformanceViewModel` 持有它的只读引用转发 `SensorTemperatureText`/`SensorPowerText`，两者在 `MainWindow` 里共享同一个实例（常驻的 `_settings.Sensor`），不是性能页和设置页各自一份。读取失败或未启用时两个属性为 `null`，`NullOrEmptyToVisibilityConverter` 让对应的文字直接消失，不显示占位符或错误码。
- **分配隔离**：LHM 的全部调用与托管分配都发生在传感器专用线程上，不进入主采集路径（进程/网络/端口）的稳态零分配统计；`--stats` 目前只统计主采集路径，尚未单列传感器分配（见 README 已知限制）。
- **打包**：`TaskMgrLite.Sensors` 是 `TaskMgrLite.csproj` 的 `ProjectReference`，自包含发布下 `LibreHardwareMonitorLib.dll` 会和 `TaskMgrLite.exe` 平铺在同一目录。`scripts/release.ps1` 发布后校验该 DLL 存在（缺失则硬失败），并把 `THIRD-PARTY-NOTICES-SENSORS.txt` 追加进发布包的 `ThirdPartyNotices.txt`；`scripts/build.ps1` 做同样的存在性检查但只警告，不阻断本地构建。
