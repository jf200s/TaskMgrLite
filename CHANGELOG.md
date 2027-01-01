# Changelog

## [Unreleased]

### 变更

- 自包含发布包默认启用复合 ReadyToRun（`PublishReadyToRunComposite=true`），把 WPF 自身程序集也预编译进启动路径。`build.ps1` 与 `release.ps1` 同步；`build.ps1 -NoComposite` 可回到非复合的小包。
- 启动性能复核（2027-01-01，同机 A,B,B,A 交替测量）：复合 R2R 对比非复合包，30 对样本中位 **−76.1ms**、均值 **−116.3ms**，95% CI **−173.8 .. −58.7**（CI 排除零）。代价实测 **+18.9MB**（137.7MB → 157.7MB）。三轮独立测量（配对 60 对 −67.5ms、配对 30 对未测出、ABBA 30 对 −76.1ms）中两轮阳性，且中位值与 2026-12-30 启动专项记录的「约 70ms」一致，当年因体积代价未采用，现改为默认采用。
- 复核本项时注意：**普通逐对配对设计在同样样本量下会给出「无差异」的相反结论**，原因是机器漂移周期接近配对周期时会产生顺序偏置。需用 A,B,B,A 每对内部交错的 ABBA 设计。本轮使用的测量脚本放在未入库的 `artifacts/` 下（该目录被 `.gitignore` 排除），如需重跑请按此设计重写，不要直接复用旧的逐对脚本。
- 新增 `--diag-flatten` 基准（`tests/TaskMgrLite.Tests/FlattenBenchmark.cs`）：分别测量稳定帧、带排序帧、搜索帧与半折叠帧下 `TreeFlattener.Flatten` 的单次耗时与托管分配。实测 500 节点下为 0.096–0.108ms/次且**零分配**，确认该路径无需优化。
- 新增配对 A/B 启动测量脚本 `artifacts/rsi/measure-paired.ps1`：逐对差分并给出 95% 置信区间，用于在单次运行方差（实测 sd 100–340ms）远大于效应量时判断优化是否真实有效。

### 说明

- 本轮还实测排除了四个优化方向，均无收益：延后创建 `ContextMenu`（`InitializeComponent` 仍 195–250ms）、关闭分层编译（210–275ms）、首份快照插队导致二次布局（`data-ready` 始终晚于 `window-loaded`，假设不成立）、后台线程预热 WPF 程序集（配对测量 CI 含零）。

## [0.2.01] - 2027-01-01

### 变更

- 端口 owner 解析改为当前端口帧直接核验：每轮查询 owner PID 的创建时间，名称按 `PID + CreateTime` 使用 1024 项有界 LRU 缓存，只有新 PID 或 PID 复用时读取完整映像路径；查询失败会清除旧身份，网络日志每 10 秒记录 owner 数量、创建时间查询、路径查询、缓存命中和总耗时。
- 新增端口 TCP4/TCP6/UDP4/UDP6 合成布局测试、截断表拒绝测试和磁盘读写字段合成偏移测试，生产解析器与测试共用同一字段读取路径。
- `MainSection` 增加 `Performance`，性能页切换现在由统一顶层导航状态驱动，性能页不会再把 VM 状态伪装成 `Processes`。
- `MainWindow.xaml.cs` 拆为窗口外壳、导航、进程操作和列表交互四个 partial 文件，保持 XAML 事件名和字段不变。
- 文件描述服务改为分阶段加载：无搜索时在首个真实数据帧后空闲预热最多 48 个候选，搜索词真正应用且非空时加载当前进程集合，后续快照只补充新进程；原有按 `ProcKey` 和路径的有界缓存继续生效。
- `release.ps1` 同时生成自包含 ReadyToRun 包和 framework-dependent 包。后者不带 .NET 运行时、不启用 ReadyToRun，包内 README 明确要求匹配的 .NET 11 Windows Desktop Runtime；两个包都生成 SHA256，发布工作流同时上传两种包。
- 新增“设置”对话框（左侧导航底部按钮）与 `AppSettings`/`AppSettingsStore`：进程采集、网络端口轮询、性能采集三条管线可分别自定义间隔（200–10000ms），保存后立即生效并持久化到 `%LOCALAPPDATA%\TaskMgrLite\settings.json`，启动时读回；`ProcessCollector`/`MetricsSession` 用唤醒事件即时对齐新节拍，`NetworkViewModel.SetInterval` 重启单飞循环但保留已加载行与搜索状态，性能页折线窗口文案随间隔更新。`MainViewModel` 新增 `MainViewModel.Settings.cs` partial，基线由 716 修正为 713。
- 性能 VM 所有权收归 `MainViewModel`：新增 `MainViewModel.Sections.cs` partial，`_performance`/`PerformanceVM` 与 `ShowProcesses`/`ShowNetwork`/`ShowPerformance`/`NotifySectionChanged` 都放回 VM，切分区时由 VM 自己的命令激活/停用，`ApplySettings` 直接调 `PerformanceVM.SetInterval` 并删掉 `SettingsChanged` 事件与窗口侧订阅；`MainWindow` 不再持有 `PerformanceViewModel`，只在首次进入性能页时注入 `PerformanceViewControl.DataContext` 并保留 `Visibility` 切换。`MainViewModel.cs` 从 713 降到 667 行，基线同步下调。
- 启动首帧专项：首份进程采集提前与主窗口 XAML 初始化并行，`Loaded` 直接应用已产出的快照；网络和性能视图改为首次进入时才创建；无搜索文件描述预热与可见行命令行扫描移到首帧后的空闲期。保持“进程创建→真实列表首个绘制完成帧”的测量口径不变。启动入口拆到 `MainViewModel.Startup.cs`，`MainViewModel.cs` 行数基线随拆分降到 663。
- 真实列表内容专项：首屏只为名称列生成真实数据容器，名称列首帧渲染后补回其余六列；PID、父 PID、CPU、内存、句柄和命令行六个后补列使用 `DisplayMemberBinding`，名称列保留树形模板。父 PID 与句柄通过文本 `Loaded` 处理恢复原 `TextMuted` 配色，命令行在同一时机恢复左对齐、灰色、截断和 ToolTip，不回退到完整单元格模板。探针分别记录真实名称首帧与完整七列首帧，避免用部分界面的较快数字代替完整界面。
- 启动白屏修复：窗口首帧前 DWM 用重定向表面的默认白色填充未绘制内容，看起来就是白色空壳。已隔离确认与 Mica、`CompositionTarget.BackgroundColor` 无关（无 Mica、深色目标的对照构建同样出现纯白帧）。`OnSourceInitialized` 改用 `SetWindowCompositionAttribute` + `WCA_REDIRECTIONBITMAP_FILL_COLOR` 把该填充色设成 `#141417`；日志记录 `[dwm] fill=True`，24H2 以下失败静默忽略。连续 10 次启动录屏采样 0 白帧，未修复的对照构建 3 次中 2 次出现 99–100% 白帧。
- 补列调度从 `ApplicationIdle` 改为名称列首帧渲染后按 `Loaded` 优先级立即执行：同机 12 对 A/B，完整七列首帧中位 1042.70ms→937.90ms（−104.8ms），名称首帧持平（768.65ms→777.95ms）。
- 首屏树状态在集合 Reset 前写入，减少一轮容器修正；树展开小三角由完整按钮改为轻量文本控件，保留鼠标与键盘路径；共享画刷冻结，数字列右对齐、名称与命令行左对齐及原有两列灰色保持不变。
- 描述缓存同步只在树形搜索帧执行：`SyncDescriptions` 增加 `needed` 参数，平铺与无搜索帧跳过整轮 `FileDescriptionService` LRU 查找（结果原本就无人读），行为不变。

- 测试与诊断代码拆分为独立控制台工程 `tests/TaskMgrLite.Tests`：自带断言 runner，保持零 NuGet 依赖，不进入发布包。
- 发布 exe 移除 `--selftest` / `--diag-perf` / `--diag-round3` / `--diag-round4` 实现；保留同名参数检测，命中时提示迁移并以退出码 2 结束。
- `build.ps1` / `check.ps1` / `release.ps1` 与 CI 改为构建并运行测试工程 exe，日志路径同步调整。
- CI 必过任务只执行文件规模检查、主程序/测试工程构建与 `--selftest`；`--diag-perf` / `--diag-round3` / `--diag-round4` 改为 `workflow_dispatch` 手动触发，失败时上传主程序与测试工程日志。
- 测试工程通过 `InternalsVisibleTo` 访问主程序内部实现；`--diag-round4` 的自路径断言改为匹配当前测试宿主。
- `check-file-size.ps1` 纳入 `tests/**/*.cs`，`SelfTest.Tree.cs` 的棘轮基线随文件迁移。
- 不依赖 WPF 的 Core/Interop 下沉为 `src/TaskMgrLite.Core` 类库，主程序通过项目引用使用；测试工程暂继续引用主程序，行为不变。

### 修复

- 高负载下进程列表周期性 250–400ms 的 UI 线程卡顿：`ApplySnapshot` 先对每个死行 `Rows.Remove`，churn 期每帧 33 个死行把 `Rows.Count` 从 537 压到 504，随后 `VisibleListSync` 以 desired 537 对比当前 504，差值 33 超过 `bulkThreshold`(32) 触发整表 `ReplaceAll`/Reset。改为只清死行缓存、不在 `Rows` 预删，由 `VisibleListSync` 按 key 差分删除；实验验证该路径的 UI 阻塞从 9 次（250–400ms）降为仅启动期 1 次，已补 ViewModel 层回归自检（33 死 + 33 新不触发 Reset）与负对照验证。
- 网络端口页快速切走再切回时，旧会话尚未结束的在途轮询（`Task.Run` 已开始则不响应取消）会与新会话并发调用 `PortOwnerIdentityCache.Resolve`，而内部 `LruCache` 不加锁；入口加私有锁串行化。
- `release.ps1` 在 Windows PowerShell 5.1 下跑到 framework-dependent 包的 finalize 阶段直接失败：`utf8NoBOM` 是 pwsh 7 专属编码值，且 README 提示正则含中文字面量，在 5.1 按 ANSI 读取无 BOM 脚本时变成乱码。改为 ASCII 锚点正则与 `[IO.File]`/`UTF8Encoding($false)` 写出，脚本恢复 ASCII-only。
- 树形展开按钮点击无法折叠/展开：`ToggleExpanded` 把当前已展开状态多取反了一次，传给 `SetExpanded` 的目标状态恒等于原状态；键盘 Left/Right 直接调用 `SetExpanded` 所以不受影响。已修正并补 ViewModel 层回归自检与负对照变异。
- 枚举失败或 SPI 结构解析异常时不再向 `SnapshotSlot` 发布空快照顶掉最后一份好数据，改由 `SampleFailed` 通知状态栏显示失败码、列表保留上一帧；CPU 基线时间只在成功帧推进，避免恢复后首帧 CPU 偏低。
- `ProcessEnumerator` 把内核实际写入的 `returnLength` 传给解析器并校验其落在容量内；`TryParseInto` 要求 `nextOffset == 0` 正常收尾，拒绝奇数 `ImageName.Length`、非 8 字节对齐或越过 `returnLength` 的偏移/指针（不再静默返回半截结果）；`CommandLineReader` 同样拒绝奇数 `UNICODE_STRING.Length`。
- 自检新增与 class 5 独立的 Toolhelp + `GetProcessTimes` 参考 Oracle（含当前进程创建时间精确比对）、独立失败快照保留、畸形 `returnLength` 边界用例；Core 分层守卫改为扫描真正的 `TaskMgrLite.Core.dll` 全部类型（含 `TaskMgrLite.Interop`）。
- 性能页切走/关窗不再在 UI 线程 `Join(2000)`：改为每轮独立的 `MetricsSession`（独立线程、停止信号和 `MetricsCollector`），后台等待退出后再释放资源，迟到结果用会话代号隔离。
- 网络端口页的本地/远程地址列改用 `LocalPort` / `RemotePort` 数值属性排序，不再按端点字符串把 `"10000"` 排在 `"80"` 前。
- 进程搜索支持文件描述：平铺与树形统一匹配映像名、文件描述和 PID（如搜 `UU` 可命中描述为“网易UU远程”的 `GameViewer.exe`）；新增独立 `FileDescriptionService` 后台预加载与按路径去重缓存，`ProcessFilter` 的 PID 子串判断改为栈上格式化保持展平零分配。
- 文件描述读取在 `OpenProcess` 返回 `AccessDenied` 时新增极小提权回退：仅当当前进程已持有提升的管理员令牌时开启一次 `SeDebugPrivilege` 并重试一次 `OpenProcess`（成功或失败都不再重复开启）；非管理员、非 `AccessDenied` 及其他所有读取/结束进程流程完全不变。
- `PortOwnerIdentityCache.Resolve` 并发回归修复：缓存内部 `LruCache` 不加锁，网络页快速切走再切回时旧会话在途轮询可能与新会话同时改写缓存；入口加私有锁串行化，`Count` 读取同步加锁。
- `release.ps1` PowerShell 5.1 回归修复：framework-dependent 分支不再使用仅 pwsh 7 支持的 `-Encoding utf8NoBOM` 和含中文字面量的正则，改为 `[System.IO.File]::ReadAllText`/`WriteAllText` 配 `UTF8Encoding($false)`，正则只匹配 ASCII 锚点；脚本恢复纯 ASCII，Windows PowerShell 5.1 与 pwsh 7 均可解析并正确生成包内 README。
- 文档一致性：`docs/ARCHITECTURE.md` 的分层守卫说明改为与实际一致（扫描 `TaskMgrLite.Core.dll` 全部类型，不再是“只扫描测试程序集”）；README 双包基线说明不再把三组不同轮次数据写成“上面两组”，标题去掉误导性的“更新于 2026-12-30”，并补自定义轮询与并发缓存的说明。
- README 性能基线按 2026-12-30 重新实测（0.2.01 分支构建，含当时 Unreleased 改动）：自包含 R2R 两轮热启动中位 1269ms / 1177ms（首样本单列），framework-dependent 热启动中位 1190ms；115 秒长跑专用工作集 mean 71.6 / max 78.3MB、统计分配 mean 0.09MB/s（max 1.78MB/s），140 秒轮 max 83.2MB、统计分配 mean 0.34MB/s（t≈128s 一次 Gen0 回收附近 10.53MB/s 单点尖峰），Gen2=0；包体 137.7MB 解压 / 61.8MB zip、framework-dependent 0.47MB 解压 / 0.3MB zip。0.2.00 历史基线保留并明确分开不合并；同步更新“硬核特性”与“已知限制”中的启动、分配、体积与 800ms 目标表述。同日交替 A/B 对照显示 0.2.00 包与当前构建在同一时段无差异（启动中位 1817ms 对 1805ms；0.2.00 包当日专用工作集 max 83.1MB，同轮负载下 83MB 级别不是当前构建回归），README 已把 0.2.00 的 812ms/69MB 标注为低负载历史快照，避免读者误读为约 45% 的启动回归。
- 原生互操作加固：`DxCoreGpuMonitor` 释放 `pAdapter` 改用 `try/finally`（`GetObjectForIUnknown` 抛异常时不再漏释放）；`NetworkThroughputReader` 的 `InOctets`/`OutOctets` 偏移改为 `Marshal.OffsetOf<MibIfRow2>` 从结构声明计算，不再写死 1208/1280；`QueryFullProcessImageNameW`/`LookupPrivilegeValueW`/`LookupAccountSidW` 增加 `ExactSpelling = true`。本机行为不变。

### 测试

- 新增 `dead rows replace incrementally without reset` 回归自检：构造 537 行首帧 + 33 个退出 + 33 个新建，断言全程只首帧 Reset 一次、33 个新行全部进入且 33 个旧 key 从 `Rows` 移除；把旧实现（`ApplySnapshot` 里 `Rows.Remove`）临时注回时该用例失败（Reset 次数 2），恢复后 161 项自检通过。为测试入口在 `MainViewModel.Startup.cs` 增加 `internal ApplySnapshotForTest`。
- 新增自检负对照脚本 `scripts/test-negative-control.ps1`（可选 `-Filter`）：临时向生产代码注入确定性 bug 并重新 `dotnet build`，确认 `--selftest` 命中预期 `[test] FAIL` 用例后按原始字节恢复并校验 SHA256；默认日志写 `%TEMP%`，不接进快速 `check.ps1`。
- 端口 owner 缓存的并发回归与自定义轮询自检：`PortOwnerIdentityCache.Resolve` 加私有锁，覆盖快速切走/切回网络页时旧会话在途轮询与新会话并发 `Resolve` 的场景（`port owner cache handles concurrent resolve`）；`AppSettings` 归一/校验/解析/持久化、频率文案格式、`ApplySettings` 下发到 VM、`ProcessCollector`/`MetricsSession`/`PerformanceViewModel` 间隔钳制与折线窗口文案各有独立用例；性能 VM 所有权收归 `MainViewModel` 后新增 `performance vm owned by main viewmodel` 用例。
- 新增 UIA 回归脚本 `scripts/test-performance-settings.ps1` 并接入 `check.ps1 -Ui` 与 `release.ps1 -Ui`：自动跑进程→性能→网络→进程三页切换（含懒创建性能 VM、走到端口页后性能页从树里消失）、打开设置对话框校验默认值/拒绝非法输入/自定义间隔即时生效（2.5Hz 进程、2.86Hz 网络、2Hz 性能且折线窗口变 30 秒）、设置持久化与恢复默认、关闭窗口后干净退出且退出码为 0；脚本启动前备份并移走用户 `settings.json`，`finally` 原样恢复。为可自动化补齐了 `PerformanceStatus`、`PerformanceWindowLabel`、`ModeText`、`SettingsSaveButton`、`SettingsCancelButton`、`SettingsResetButton` 的 `AutomationId`。
- 启动专项新增 `startup data is idempotent` 回归；最终 `check.ps1 -Ui -StartupRuns 3` 通过：159 项自检 0 失败，文件规模 137 files / 0 failures / 0 warnings，`diag-perf`、`diag-round3`、`diag-round4`、树形/平铺选中、右键菜单、网络视图、性能/设置和三个搜索诊断均通过。
- 启动专项最终同机 A→B→B→A 循环、每个版本 12 次热启动：优化前中位 1225.4ms（1179.3–1263.2），最终版 1146.1ms（1101.4–1202.1），减少 79.3ms，约 6.5%；没有达到 2 倍，也没有改测量口径。纯暗色对照只再快约 80ms，保留现有 Mica 外观；复合 R2R 热启动只再快约 70ms，却增加约 20MB 且本次冷启动更慢，未采用。原始 CSV 与完整门禁日志保存在 `artifacts/startup-opt/`。
- 真实列表内容专项最终同机 A→B→B→A 循环、每个版本 16 次正式热启动（另 2 次预热不计）：真实名称首帧由 1211.1ms 降到 900.2ms，减少 310.9ms / 25.7%；完整七列首帧由 1211.1ms 降到 1183.15ms，减少 27.95ms / 2.3%；数据准备完成到名称首帧由 353.6ms 降到 70.1ms。最终 `check.ps1` 退出 0：138 个文件 0 失败 / 0 警告，Release 构建 0 警告 / 0 错误，159 项自检通过，三个诊断均退出 0。实际窗口检查七列、对齐、树折叠/展开与 PID 排序；配色处理确认在完整列首帧前生效。原始证据见 `artifacts/content-startup-opt/`。

### 验证

- 0.2.01 发布前回归（2027-01-01，Windows 11 / .NET 11.0.100）：Release 构建三工程各 0 警告 0 错误；`check-file-size` 138 个文件 0 失败 0 警告；`--selftest` 162 passed / 0 failed；`--diag-perf` 6/6、`--diag-round3` 3/3、`--diag-round4` 3/3 均 exit 0；`--diag-bench` 5000 节点全乱序 200 次 p99=33.982ms、每次分配 0.1KB（本机当次负载，低于 50ms 验收线）。
- UAC 提权重启无法自动化，仍需手动确认一次；两个 GitHub 工作流未在本地真实触发。

## [0.2.00] - 2026-12-06

### 变更

- 树形模式支持同级排序：根节点一组、每个父进程下的子节点各一组，组内按当前所选的列和方向排序；父子始终相邻，点列头就地重排，不再切回平铺，箭头也不再变暗。
- 没有选择排序列时，同级按名称（忽略大小写）、PID 稳定排序，不再跟随 `NtQuerySystemInformation` 的返回顺序；排序列相同的行按 PID、创建时间升序决胜，避免每帧重排时相等的行来回跳。
- 搜索不再强制切换平铺：树形下只由匹配的进程重建树，父进程不匹配的行升为根、深度从 0 起算，展开箭头只跟着匹配的子进程出现；搜索期间折叠状态保留，清空搜索后恢复。平铺下仍靠视图过滤隐藏行。
- 提权重启的 `UiState` 不再因搜索非空强制平铺，保持保存时的视图模式。
- 状态栏：树形显示“ · 按 X 升序/降序”，不再显示“（按 X 的排序已保留，切回平铺恢复）”；平铺下搜索生效时计数写成“可见 / 总数 条”。顶部计数在树形搜索时就是“匹配 / 全部”。搜索词变化后状态栏立即刷新，不再等下一次快照。
- `TreeFlattener.Flatten` 新增可选参数 `TreeOrderOptions`（同级排序 + 搜索过滤），默认值保持旧行为；新增 `SiblingComparer`（≤64 用插入排序、更大用堆排序，避开 `Array.Sort` 每次调用都分配）、`SiblingLayout`（记住上一次的同级顺序）、`NodeOrderValues`、`TreeOrderOptions`。
- 删除 `SortState.IsSuspended` 和 `MainViewModel.SortArrowOpacity`；`VisibleListSync.Apply` 新增 `forceReplaceAll`，整表换序时一次 Reset 代替几百次 Move；杀进程树仍按完整结构，不受搜索过滤影响。
- 假数据生成器从 `MainViewModel` 拆出，成为独立的 `FakeProcessData`（只负责造数和每秒改写，生成的 400 行与拆分前逐字段一致）；`MainViewModel.cs` 降到 949 行，文件规模基线同步下调。
- 自检从 72 条增加到 107 条：同级排序与搜索过滤的用例在 `SelfTest.TreeOrder.cs`，其余新增用例覆盖换组节点的排序、采集枚举失败节流、端口状态聚合与日志、Core 分层守卫，以及拆分出来的数据层、可见行和状态文案。
- 端口视图 owner 名字改为核验创建时间后采用（`PortOwnerIdentity.Resolve`），避免 PID 在 2Hz 端口帧与 1Hz 进程快照之间被复用时把旧进程的名字安在新进程上；身份快照改用 `Volatile.Read`/`Volatile.Write` 由 UI 线程发布、端口轮询后台线程读取，不再直接碰只应由 UI 线程访问的 `_table`；`PortSnapshot` 携带已核验的 `ProcessNames`。
- `SystemDiskReader`（`NtQuerySystemInformation(SystemPerformanceInformation)`，未文档化结构）新增两层哨兵，防止"状态码成功但字段已经错位"的静默错误：`returnLength` 必须覆盖到 `WriteOffset` 字段末尾；换算出的瞬时速率必须落在 100GB/s 物理上限内。任一哨兵失败只把该帧标记无效，不抛异常，UI 回退显示"—"。`--diag-perf` 补一条真机冒烟确认校验链路没被绕过。
- 新增 `--diag-bench`（`Core/ListSyncBenchmark.cs`）：对 5000 个稳定 key 的目标列表做全乱序重排压测（强制走 `VisibleListSync.Apply` 最坏情形的逐条 `RemoveAt`/`Insert` 路径，不触发批量 Reset），200 次取 p50/p99/max 延迟和分配字节数。结果 p99 ≈15ms、每次分配 ≈0.1KB，确认当前实现在 5000 节点规模下不需要重构（详见 BACKLOG.md）。
- 进程列表新增键盘导航：`Home`/`End` 跳首末行，`PageUp`/`PageDown` 按视口可容纳行数整页移动（行高优先取已实例化容器的真实 `ActualHeight`，拿不到时退回估算值），首字母 type-ahead（1 秒内连续按键追加前缀、大小写无关，从当前选中行之后查找并绕回表头）。纯计算逻辑（`Core/ListNavigation.cs`、`Core/TypeAheadMatcher.cs`）与 WPF 接线（`Views/ProcessListKeyboardNavigation.cs`）分离；`ScrollIntoView` 对虚拟化列表走 `BringIndexIntoView`，只实例化目标行本身。
- UIA 客户端语义（`AutomationPeer`/`AutomationProperties`，让 Name/Level/ExpandCollapseState 对 UIA 可读）标记 **Won't Fix**：现有键盘导航已满足核心需求，引入 UIA 会增加不必要的内存开销（Round 4 实测附加后上限 63.6MB，高于不附加的基线），对日常使用收益极低；详见 BACKLOG.md。
- 树杀竞态（点击时快照之后新出生的后代不在计划内）定下设计基调：best-effort 杀树 + 杀后只读核验 + 发现遗漏才提示，不自动重杀；重试会以幸存者为根重新走完整的快照→计划→KillMany→核验流程。基调已定，尚未实现，详见 BACKLOG.md。
- 行为说明：树形的同级排序和平铺一样不是实时的。只有重新点列头（排序列或方向变化）才整组重排；新出现的行（新进程、换了父进程、折叠或过滤后重新出现）按当前数值插入所在同级组，已有的行不动；数值每秒变化不会让行移动。实测这样做之前，树形按 CPU % 排序时 UI 线程每秒分配约 4.5 MB、行每秒跳动，改后回落到与默认顺序相同的几十 KB。

### 修复

- 树形同级排序：换了父进程的行（父进程退出后被提升为根）会带着旧同级组的位置参与新组排序，把原有的行挤到后面当成新成员重排；现在换组的行一律按新成员处理，已有的行保持原顺序。
- `--diag-search-empty` 的默认搜索词是 `svchost`（匹配 84 行），不传 `--diag-term=` 必然失败；该模式的默认词改为保证无匹配的 `__taskmgr_no_such_process__`。
- 端口视图零行且同时出现“被拒绝”和“出错”时，状态以出错为准，不再显示成“无权限读取”。

### 工程

- 发布门禁：`release.ps1` 要求 `-Version` 与 csproj 的 `<Version>` 一致（不传则取 csproj 的值），工作区有未提交改动时中止（`-AllowDirty` 放行），`-SkipTests` 产出的包名带 `-untested`；发布工作流不再把标签名内插进脚本，发布前先跑文件规模检查，加 `timeout-minutes` 与 `concurrency`，action 固定到提交 SHA。csproj 开启 `TreatWarningsAsErrors`。
- CI 补 `--diag-round3`、`--diag-round4`，加超时与并发限制；`check.ps1 -Ui` 与 `release.ps1 -Ui` 纳入网络端口视图的 UIA 回归和三个搜索滚动诊断；启动测量读不到结果时改为失败。
- 可观测性：采集枚举失败、端口表读取失败、UI 状态文件读写失败、命令行 / 详情读取异常、提权启动失败都会写日志并带原因；枚举失败按 10 秒节流，端口表失败只在状态变化时记录。
- 分层：`SearchScrollDiagnostics`、`StartupProbe` 移到 `Diagnostics/`，`CommandLineService`、`ProcessDetailsService` 移到 `ViewModels/`，`ElevationHelper` 不再依赖 `Application`；新增自检守卫，`Core/` 下的类型不得引用 UI 类型。
- 拆分：`TreeModel.cs` 按类型拆成 `TreeFlattener.cs`、`TreeSelection.cs`、`CollapseState.cs`、`VisibleListSync.cs` 等；`MainViewModel.cs` 抽出 `ProcessRowTable`、`TreeVisibility`、`ProcessStatusText`、`ProcessStatsReporter`、`RowDetailsLoader`，从 949 行降到 727 行；`SelfTest.Tree.cs` 的折叠用例拆到 `SelfTest.TreeCollapse.cs`，降到 642 行并移出基线。
- 清理：删除无引用的公共成员；修正与代码不符的过期注释（DXGI→DXCore、性能页刷新节流、P/Invoke 归属说明）；端口表的原生声明归到 `Interop/PortNative.cs`。
- 文档：`docs/perf-api-selection.md` 标注 GPU 结论已被 0.1.05 的 DXCore 实现取代；README 的启动数据统一到 0.1.03 口径并保留 0.1.01 历史值，补充其余脚本说明；`traces/`、`startup-results.csv` 进 `.gitignore`。
- 规范：`docs/CODE_STANDARDS.md` 补充精简规则（强关联的小类型可同文件、不为压行数牺牲可读性、不留没有调用方的公共成员、同一事实单一来源）和 300 / 500 行两个评审检查点，README 不再手写自检条数；新增 `docs/COMMIT_CONVENTION.md`（正文写为什么、怎么做、影响，页脚用 `Test:` 等固定键记录验证，修复与复现它的自检同一提交，类型增加 `perf`、`build`、`ci`，补分支与合入规则）；PR 模板要求说明修改后超过 500 行的文件、基线提交与合入方式。
- 编码：源文件统一为不带 BOM 的 UTF-8（以 `.editorconfig` 为准），此前 40 个文件混用；只删掉文件开头的 BOM 字节，没有行为变化。

### 验证

- Release 构建 0 warning / 0 error（`TreatWarningsAsErrors` 已开启）；`check-file-size` 105 个文件 0 失败 0 提示。
- `--selftest`：107 passed, 0 failed；`--diag-perf` / `--diag-round3` / `--diag-round4`：exit 0。
- `check.ps1 -Ui -StartupRuns 3`：UIA 的树形/平铺选中、右键菜单 4 项、网络端口视图通过；三个搜索滚动诊断 exit 0；启动 3 次 816 / 834 / 828ms。
- `release.ps1 -Version 0.1.05 -Ui`：publish、自检、三个 diag、三个 UIA 脚本、三个搜索诊断全部通过；打包 261 个文件（zip 60.1MB），包内无 PDB / XML / 日志。
- 未验证：UAC 提权重启流程（`ElevationHelper` 改为由界面层负责退出当前实例）无法自动化，需要手动点一次确认；两个 GitHub 工作流只做了语法检查，没有真实触发。

## [0.1.05] - 2026-11-27

### 变更

- GPU 采集整体迁移到 DXCore（`dxcore.dll`）：删除 `GpuMemoryReader` 与 `DxgiNative`，不再使用 `IDXGIAdapter3.QueryVideoMemoryInfo`。
- 新增全系统 GPU 引擎占用率：`AdapterEngineRunningTimeMicroseconds` 逐引擎差分，整卡取各引擎最大值（与任务管理器一致，NVENC 忙时会高于 3D）。
- 显存改为全系统口径：总量取 `DedicatedAdapterMemory`，已用取 `AdapterMemoryUsageBytes` 的 Resident（与 PDH `Dedicated Usage` 逐字节一致）。
- 选卡按专用显存最大的硬件适配器，软件适配器（WARP）排除；初始化失败自动降级为 N/A。
- GPU 卡片新增 60 秒折线图：动态量程（近 20 秒峰值 ×1.2，封顶 100%）并显示当前量程；文字改为“全系统专用显存”。

### 验证

- Release 构建 0 warning / 0 error；`check-file-size` 81 个文件 0 失败。
- `--diag-perf`：5 passed，新增 DXCore 冒烟与显存校验；稳态 0 B（含逐引擎与显存查询）。
- 逐引擎占用率与 PDH `GPU Engine` 编号、数值一一对应；显存与 PDH `GPU Adapter Memory` 一致。
- 高负载实测（RTX 5060）：占用率 30–100% 正常跟随，折线动态量程可读。

## [0.1.04] - 2026-11-26

### 新增

- 独立“性能”视图：CPU 总体、物理内存、系统磁盘吞吐、系统网络吞吐、GPU 显存与预算。
- 原生采集层：`GetSystemTimes`、`GlobalMemoryStatusEx`、`GetPerformanceInfo`、`NtQuerySystemInformation`、`GetIfTable2/GetIfEntry2`、SMBIOS Type 17、DXGI 显存。
- 60 秒环形历史 + 原生 `Polyline` 折线图，点集只创建一次；固定坐标系 + Viewbox 防止平坦曲线被拉伸归一化。
- `--diag-perf`：原生结构体布局、首/次帧契约、稳态零分配、SMBIOS/DXGI 降级检查，并接入 CI 和发布脚本。

### 变更

- 顶部导航新增“性能”，与“进程”“网络端口”互斥；性能页生命周期由 `MainWindow` code-behind 驱动，切走立即停止 1Hz 采集线程。
- 性能页文本与折线 1Hz 刷新；`ScrollViewer` 保证小窗口可滚动到 GPU 卡片。
- GPU 占用率固定 N/A；DXGI 显存 usage 明确标注为本进程口径，全系统占用不引入 PDH。
- CI 增加 `TaskMgrLite-Plus` 分支 push 触发和 Perf contract 步骤。

### 验证

- Debug / Release 构建：0 warning / 0 error。
- `--selftest`：72 passed, 0 failed。
- `--diag-perf`：4 passed, 0 failed（原生布局 / 首次帧 / 稳态零分配 / 可选硬件 smoke）。
- 真机 1Hz 性能页：采集器稳态 0 B/次；页面激活 `--stats` 约 0.20–0.24MB/s，切走后 0.08–0.09MB/s。
- 性能页线程生命周期：25 → 26 → 25，日志 `loop exit` + `deactivate joined=True`。
- `check-file-size`：81 个文件 0 失败；GitHub Actions push 与 PR 均通过。

## [0.1.03] - 2026-11-26

### 新增

- 独立“网络端口”视图：左侧导航切换，全系统 TCP/UDP IPv4/IPv6 列表，2Hz 后台轮询。
- 端口列表支持按协议、地址、状态、PID、进程名搜索，列头排序，完整虚拟化（Recycling）。
- 端口帧按 `协议 + 本地端点 + 远程端点 + PID` 做 UI Diff；无变化时零 `CollectionChanged`。
- 进程名通过当前进程快照做内存映射，不新增 `OpenProcess` / P/Invoke。
- 文件规模标准与 `check-file-size.ps1`：硬上限 + 存量棘轮，已接入本地检查和 CI。
- 正式 UIA 回归脚本 `scripts/test-network-view.ps1`。

### 变更

- 删除进程详情底部的旧端口查询面板、`PortQueryState`、`QueryPortsCommand` 和 `PortReader.Read(pid)`。
- `PortReader.ReadAll()` 成为唯一端口读取入口，稳定排序后直接供 UI Diff。
- 切回“进程”立即停止端口轮询并释放端口行；进程列表集合保持驻留，不重建。
- 网络端口视图抽离为 `Views/NetworkView.xaml`，MainWindow 只保留导航和容器切换。
- 进程/端口列头共用 `SortHeaderTemplate`，消除重复排序箭头 XAML。
- `SelfTest` 拆为 `SelfTest.cs/Core/Tree/Snapshot/Ports` partial 文件。
- 设计文档归档到 `docs/design/`，新增 `docs/CODE_STANDARDS.md`。

### 验证

- Release 构建：0 warning / 0 error。
- `--selftest`：72 passed, 0 failed。
- `--diag-round3` / `--diag-round4`：exit 0。
- UIA：端口视图 342 端口仅生成 27 个行容器；PID 升降序、进程名搜索（42/339）、切回进程后集合非空。
- 进程列头 PID 升降序 UIA 通过。
- 交流供电热启动各 10 次：当前中位 844.5ms（剔除两次 3s 级扫描后典型 800.5ms），同机 0.1.02 基线 787.5ms。
- `[enum]`：当前 1.6KB 均值 / 61KB max，基线 2.3KB / 61KB；无 XAML 重构导致的分配升高。
- 网络视图：CPU 0.36–0.38s/10s，专用工作集 65.2–65.8MB，Gen2=0。

## [0.1.02] - 2026-11-22

### 新增

- 按需网络端口查询：选中进程后手动查询 TCP/UDP IPv4/IPv6，显示本地/远程地址与 TCP 状态。
- 查询状态机使用 Version + CurrentKey 防串号；切换选中行立即清空端口、状态和缓存。
- `AccessDenied` 显示“无权限读取”，部分表失败显示已加载数量，不弹全局异常。

### 变更

- 数值列首次点击默认降序，文本列保持升序。
- 命令行禁用排序并 Toast 提示；列头弱化，不可排序。
- 树形下保留排序箭头，降低透明度表示挂起；箭头改为 Accent 色。
- 模式按钮改为动作文案（切到树形 / 切到平铺）。

### 验证

- `--selftest`：69 passed, 0 failed。
- UIA：TCP4/TCP6/UDP4 端口、查询中禁用、切换行清空、排序/模式交互均通过。

## [0.1.01] - 2026-11-22

### 新增

- 树形模式 Left/Right 折叠/展开。
- 树形/平铺往返保留列排序，列头显示 ▲/▼。
- 提权重启恢复搜索词、折叠集合、视图模式和列排序。
- 命令行 `AccessDenied` / `Error` 30 秒惰性重试。
- 批量替换后保持仍可见的选中行。
- 应用图标覆盖 exe、窗口和发布包。

### 修复

- 折叠时选中态迁移到被折叠节点，详情面板不清空。
- `ToggleExpanded` 目标状态取反。
- 右键菜单 UIA 等待真实主窗口，避免隐藏窗口时序失败。

### 验证

- `--selftest`：65 passed, 0 failed。
- `--diag-round3` / `--diag-round4`：通过。
- UIA：排序往返、提权恢复排序、排序箭头、折叠后切平铺选中、右键菜单 4/4。
- 0.1.01 性能重测：启动 10 次中位 813ms；125 秒长跑专用工作集 max 69.1MB。

### 发布

- 包：`TaskMgrLite-win-x64-0.1.01.zip`（59.9MB，260 files / 137.8MB unpacked）。
- SHA256：`7B9AAFB97BC9449BB7F839E48021D484A0CAD718F9D783648C59A5356DB15258`。
