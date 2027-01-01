# TaskMgrLite

[![CI](https://github.com/jf200s/TaskMgrLite/actions/workflows/ci.yml/badge.svg)](https://github.com/jf200s/TaskMgrLite/actions/workflows/ci.yml)

> 当前版本 **0.2.01** · [Release](https://github.com/jf200s/TaskMgrLite/releases/tag/v0.2.01) · [Changelog](CHANGELOG.md)

一个为“更快到达”而做的 Windows 任务管理器替代品。不是信息更多，而是启动更快、操作路径更短、底层解析更干净。

![TaskMgrLite](docs/screenshot.png)

## 硬核特性

- **原生解析，不走 WMI / PerformanceCounter**：一次 `NtQuerySystemInformation(SystemProcessInformation)` 拿全量进程，unsafe 偏移直读，零分配解析。
- **渐进真实首帧**：默认提供自包含 ReadyToRun 发布包；首屏先绘制当次采集的真实进程名称，再补全其余六列，不用空窗口或旧数据凑启动数字。2026-12-31 同机 16 组交替 A/B：名称首帧中位 **900ms**、完整七列 **1183ms**，同轮基线均为 **1211ms**，详见下文性能基线。
- **极低分配**：1Hz 采集稳态 `[enum]` 分配多数为 0（2026-12-30 的 140 秒轮次 140 行中仅 1 行非零 76KB），进程视图 115 秒长跑统计均值 **0.09MB/s**（2026-12-30，max 1.78MB/s）；同日另一轮 140 秒长跑均值 0.34MB/s，其中一次 Gen0 回收附近有 10.53MB/s 的单点尖峰，其余采样远低于此。性能页激活时总体约 **0.20–0.24MB/s**，切走后回到 **0.08–0.09MB/s**，性能采集器本身稳态 **0 B/次**（0.2.00 实测）。
- **300+ 进程可用**：树形结构在采集侧建 parent→children 索引，UI 侧 O(n) 展平为可见行，交给 ListView 虚拟化。
- **不可变快照 + 原子交换**：采集线程只生产不可变数组，UI 无锁读取；UI 忙时覆盖式丢弃旧快照，不排队。
- **命令行懒加载**：只在行进入可视区或选中时走 `OpenProcess + NtQueryInformationProcess(60)`，LRU 512；`AccessDenied` / `Error` 失败缓存 30 秒，到期后该行下次被请求时重读（惰性过期，没有定时器）。
- **详情面板**：选中行才读取全路径、用户名、命令行；启动时间/PID 等直接来自快照，不重新枚举。
- **独立网络端口视图**：左侧导航切换全系统 TCP/UDP（IPv4/IPv6），默认 2Hz 后台轮询（可在设置页自定义）、按 Key Diff、搜索/排序、进程名反查、完整虚拟化；不在进程采集路径上，切出立即停止。
- **独立性能视图**：左侧导航切换 CPU、物理内存、系统磁盘/网络吞吐、GPU 显存与引擎占用率；视图与 VM 首次进入时才创建，全部走原生 API，60 点环形历史 + 原生 `Polyline` 折线，默认 1Hz 采集/刷新（可在设置页自定义，窗口时长随间隔伸缩），切走立即停止采集线程。GPU 部分走 DXCore：全系统专用显存 + 各引擎取最大值的占用率（与任务管理器同口径），不引入 PDH/WMI。
- **完整右键菜单**：打开文件所在位置、复制 PID、复制路径、结束进程、结束进程树；空白处右键刷新。
- **树杀按快照 DFS 后序**：后代先于祖先，逐个报告成功/失败；PID 复用用创建时间校验。杀树只覆盖点击时的快照（见已知限制）。
- **端口 owner 身份核验**：每轮端口帧里的 owner PID 核验当前创建时间，名称按 `PID + 创建时间` 有界缓存（并发 Resolve 加锁串行化），只有新 PID 或 PID 复用时才读取完整路径；核验失败退回“未知”，不显示旧进程的名字。
- **磁盘吞吐双重哨兵**：读取未文档化的 `SystemPerformanceInformation` 时同时校验返回长度和换算后的速率是否在物理可能范围内，防止 Windows 更新导致的字段错位被静默显示成错误数字。
- **排序可保留**：数值列首次点击降序、名称升序；命令行列不支持排序；树形下点列头就地重排同级、箭头保持高亮，父子始终相邻。批量替换后仍保持选中行。
- **键盘导航**：Left 折叠、Right 展开；Home/End 跳首末行，PageUp/PageDown 按视口整页移动，首字母 type-ahead 跳转（1 秒内连续按键追加前缀），全部兼容虚拟化，不强制实例化跳过的行；不引入 TreeView，也不做 UIA AutomationPeer（见已知限制）。
- **提权状态恢复**：提权重启前保存搜索词、折叠集合、视图模式和列排序，新进程恢复。
- **Windows 11 外观**：DWM 圆角 + Mica（90% 暗色罩层），失败自动回退纯暗色；交替行背景提升长列表可读性。首帧前用 `WCA_REDIRECTIONBITMAP_FILL_COLOR` 把 DWM 未绘制表面的填充色设成 `#141417`，防止启动瞬间出现白色空壳（24H2 以下不支持该属性时静默忽略）。
- **零依赖测试工程**：独立 `tests\TaskMgrLite.Tests` 用自带断言 runner 覆盖树、折叠、同级排序与搜索过滤、排序状态、端口 Diff、快照所有权、越界解析、缓冲区增长、批量 Reset、假数据隔离、端口身份核验、磁盘读数哨兵、键盘导航等用例，清单见 `tests/TaskMgrLite.Tests` 内 `SelfTest*.cs` 的注册列表；另有一次性压测入口 `--diag-bench`，用于验证 `VisibleListSync` 在 5000 节点规模下的延迟与分配（见 BACKLOG.md）；不随发布包分发，也不引入 xUnit/MSTest 等 NuGet 包。

## 性能视图预览

![性能视图](docs/performance-view.png)

## 系统要求

- Windows 10 / 11，x64。
- 自包含包不需要安装 .NET；framework-dependent 包需要匹配的 .NET 11 Windows Desktop Runtime（win-x64）。
- 普通权限即可启动；读取/结束受保护进程时会提示提权重启。
- Windows 10 没有 Mica，会自动使用纯暗色窗口。

## 快速开始

从 [GitHub Releases](https://github.com/jf200s/TaskMgrLite/releases/latest) 下载并解压后直接运行：

```powershell
TaskMgrLite.exe
```

双击 exe 即可，默认使用真实进程数据。

建议创建一个快捷方式指向它（不需要任何参数）：

```text
D:\path\to\TaskMgrLite.exe
```

假数据压测模式（400 行，用于 UI 压测）需要显式加 `--fake`。

## 命令行参数

| 参数 | 作用 |
|---|---|
| `--real` | 使用真实进程数据（默认行为，保留以兼容旧快捷方式和脚本） |
| `--fake` | 假数据压测模式（400 行），不与 `--real` 同时使用时生效 |
| `--stats` | 每 2 秒输出专用工作集/工作集/私有提交/GC/句柄/分配速率 |
| `--diag-search` | 真实窗口回归：虚拟化列表滚到底再搜索，断言首项重新可见、计数为过滤后的值 |
| `--diag-search-restore` | 真实窗口回归：以保存的搜索词启动，断言第一屏就有可见结果 |
| `--diag-search-empty` | 真实窗口回归：用一个保证无匹配的搜索词（默认 `__taskmgr_no_such_process__`，可被 `--diag-term=` 覆盖），断言 0 行且显示空结果状态 |
| `--probe-exit` | 启动 3 秒后自动退出，用于启动测量 |

示例：

```powershell
.\TaskMgrLite.exe --stats
.\TaskMgrLite.exe --fake
.\TaskMgrLite.exe --diag-search
.\TaskMgrLite.exe --diag-search-restore
.\TaskMgrLite.exe --diag-search-empty
```

### 测试与诊断

测试与诊断代码已拆分到独立工程 `tests\TaskMgrLite.Tests`，不进入发布包。先执行
`.\scripts\build.ps1` 或 `.\scripts\check.ps1`，再运行：

```powershell
$tests = '.\tests\TaskMgrLite.Tests\bin\Release\net11.0-windows\TaskMgrLite.Tests.exe'
& $tests --selftest      # 纯逻辑自检，清单见 SelfTest.cs 注册列表
& $tests --diag-round3   # 命令行读取、PID 复用保护、受控进程树杀
& $tests --diag-round4   # 全路径/用户名读取、Explorer 参数校验、刷新唤醒
& $tests --diag-perf     # 原生布局、帧契约、稳态零分配、SMBIOS/DXCore 降级
& $tests --diag-bench    # VisibleListSync 5000 节点延迟与分配压测
```

主程序不再包含这些入口：`TaskMgrLite.exe --selftest` 等旧参数会提示迁移并以退出码 2 结束。

CI 的必过任务只执行文件规模检查、主程序和测试工程构建以及 `--selftest`；四个诊断参数依赖真实性能与系统信息，在 Actions 里通过 `workflow_dispatch` 手动触发。

自检本身是否有效（不是“永远假绿”）可用自检负对照脚本单独验证：

```powershell
pwsh -NoProfile -ExecutionPolicy Bypass -File scripts/test-negative-control.ps1
# 只跑名称匹配正则的用例：-Filter '^command-line-'
```

脚本先做 clean build 并确认 `--selftest` 全绿，再逐例临时改写 `src/TaskMgrLite.Core/` 生产源码、重新 `dotnet build`，要求测试进程非零退出且输出匹配对应的 `[test] FAIL  <用例名>:`（编译失败判该例失败、绝不跑旧 exe），并在 `finally` 中写回原始字节、校验 SHA256；全部结束后重建再跑全绿自检，同时核对 `git status --porcelain` 与开始前完全一致。日志和 `summary.json` 默认写到 `%TEMP%\TaskMgrLite\negative-control\`（可用 `-OutDir` 指定），不污染工作区。因为每例都要改源码并重编译（全量约半分钟），它默认不接进日常快速门禁 `scripts/check.ps1`，按需手动运行。

## 使用说明

- **搜索**：顶部搜索框按映像名、文件描述或 PID 过滤（平铺和树形同一口径），150ms 防抖；文件描述由独立后台线程分阶段加载，无搜索时只在首个真实数据帧后做有限空闲预热，搜索生效后加载当前进程集合，并按 exe 路径去重缓存；补齐后仅在搜索生效时合并刷新；树形下只由匹配的进程重建树，父进程不匹配的行升为根、深度从 0 起算，折叠状态保留，清空搜索后恢复原状；平铺下靠视图过滤隐藏行。
- **树形 / 平铺**：右上角按钮显示下一步动作（切到平铺 / 切到树形）。树形下点 ▾ / ▸ 展开或折叠；选中行后按 Left 折叠、Right 展开。
- **排序**：数值列（PID、CPU、内存、句柄等）首次点击降序，名称升序；列头 ▲/▼ 使用 Accent 色。树形下点列头就地重排同级、箭头不再变暗；没有排序列时同级按名称（忽略大小写）、PID 稳定排序。命令行是懒加载，不支持排序，点击会提示。
- **详情面板**：选中任意行，底部显示名称、PID、父 PID、启动时间、用户名、完整路径和命令行。
- **网络端口**：左侧导航切到“网络端口”，全系统列表默认每 500ms 刷新（可用“设置”调整）；按协议、地址、状态、PID、进程名搜索，点列头排序。切回“进程”立即停止轮询，进程列表保持原样；普通权限失败显示“无权限读取”。
- **性能**：左侧导航切到“性能”，CPU/内存/磁盘/网络/GPU 原生指标默认 1Hz 刷新（可用“设置”调整，折线窗口为最近 60 个采样点，时长随间隔变化）；窗口高度不足时可滚动。切走后采集线程立即停止。
- **右键行**：打开文件所在位置、复制 PID、复制路径、结束进程、结束进程树。
- **右键空白处 / 表头**：只有“刷新”，立即唤醒采集线程采一次，不改变当前采集节拍。
- **结束进程结果**：右下角非阻塞 Toast；失败可点“详情”，拒绝访问时出现“提权重启”。Toast 8 秒自动隐藏。
- **权限不足**：Toast 里的“提权重启”会用 `runas` 重启，并恢复搜索词、折叠集合、视图模式和列排序；也可以直接右键 exe 选择“以管理员身份运行”。当前进程已是管理员时不再显示“提权重启”，改为提示“已是管理员权限，可能是系统保护进程”（如 PPL），避免无效的重启循环。
- **设置**：左侧导航底部“设置”按钮打开设置对话框，可分别自定义进程采集、网络端口轮询、性能采集的间隔（200–10000ms，独立于默认值）；保存后立即生效并写入 `%LOCALAPPDATA%\TaskMgrLite\settings.json`，下次启动自动恢复。

## 性能基线（0.2.00 与 0.2.01 本机实测，2026-12-06 至 2026-12-31）

Windows 11 / .NET 11.0.100。启动和长跑不是同一轮测量。0.2.01 在 2026-12-30 的数据用 `scripts\build.ps1` 与 `scripts\measure-startup.ps1` 测得，2026-12-31 的真实列表内容专项用 `artifacts\content-startup-opt\Measure-ContentAB.ps1` 测得，只与同轮基线比较。0.2.00 发布包的历史数据保留在下面，各组不合并统计。framework-dependent 包单独测量，不与自包含包混在一组。

- 真实列表内容专项最终 A/B（2026-12-31，自包含 R2R，交流供电、真实进程数据、同机 A→B→B→A 循环；每个版本 16 次正式热启动，另有 2 次预热不计入统计）：
  - 进程创建到真实名称列表首帧：基线中位 **1211.1ms**（1174.1–1260.4），最终版 **900.2ms**（858.2–951.7），减少 **310.9ms，约 25.7%**。首帧包含当次采集的真实进程，不是空列表、占位数据或上一帧旧数据。
  - 进程创建到完整七列首帧：基线中位 **1211.1ms**，最终版 **1183.15ms**（1134.6–1220.9），减少 **27.95ms，约 2.3%**；名称首帧与完整列首帧分别报告，不把较快的名称数字冒充完整界面。
  - 数据准备完成到真实名称首帧：基线中位 **353.6ms**，最终版 **70.1ms**，减少 **283.5ms，约 80.2%**。最终版保留七列、数字右对齐、父 PID 与句柄的原灰色、树展开/折叠和列排序。原始 CSV、逐轮日志、门禁与构建哈希见 `artifacts/content-startup-opt/优化报告.md`。

- 启动首帧专项最终 A/B（2026-12-30 23:20–23:33，自包含 R2R，交流供电、真实进程数据、同机 A→B→B→A 循环，每个版本 12 次热启动）：
  - 优化前中位 **1225.4ms**（1179.3–1263.2），最终版中位 **1146.1ms**（1101.4–1202.1），减少 **79.3ms，约 6.5%**；测量口径仍是进程创建到真实列表首个绘制完成帧，没有改用空窗口时间。
  - 未达到 2 倍目标。剩余时间主要是 .NET/WPF 初始化、窗口创建与真实列表渲染；纯暗色只再快约 80ms，未牺牲现有 Mica 外观；复合 R2R 只再快约 70ms，却增加约 20MB 且本次冷启动更慢，未采用。原始 CSV 和门禁日志在 `artifacts/startup-opt/`。**2027-01-01 复核**：同机 A,B,B,A 交替 30 对测量得中位 **−76.1ms**、均值 −116.3ms，95% CI −173.8..−58.7（CI 排除零），与当年「约 70ms」一致；代价实测 **+18.9MB**（137.7MB → 157.7MB）。已改为默认使用复合 R2R，`build.ps1 -NoComposite` 可回到较小的非复合包。注意普通逐对配对设计在同样样本量下会给出「无差异」的相反结论（顺序偏置），复核本项请用 A,B,B,A 内部交错的 ABBA 设计。
- 启动专项前构建启动（2026-12-30，自包含 R2R，交流供电、真实进程数据，10 次）：
  - 第 1 轮：2973 / 1381 / 1426 / 1254 / 1197 / 1278 / 1269 / 1269 / 1217 / 1192ms。首个样本 2973ms 是冷启动，单独统计；其余 9 次热启动中位 **1269ms**（min 1192 / max 1426）。
  - 第 2 轮：1284 / 1144 / 1182 / 1214 / 1208 / 1140 / 1175 / 1177 / 1239 / 1111ms。首个样本 **1284ms** 单列；9 次热启动中位 **1177ms**（min 1111 / max 1239）。
  - 两轮中位数相差约 90ms，属机器负载波动；典型值取第 2 轮的 1177ms。
- 双包启动对比（2026-12-30，同一台机器各 10 次，首个样本单列，后 9 次取热启动中位）：
  - 自包含 R2R：首个样本 1284ms；热启动中位 **1177ms**（1111–1239ms）。
  - framework-dependent：首个样本 1350ms；热启动中位 **1190ms**（1145–1305ms）。
  - 两者差距在噪声范围内；自包含包不要求目标机预装 .NET，仍是默认推荐。
- 长跑统计（2026-12-30，`--stats`，真实数据，未选中详情，`[enum]` 行多数为 0）：
  - 115 秒轮（57 个采样，约 472–511 个进程）：
    - 专用工作集：min 55.8 / mean 71.6 / max **78.3MB**
    - 工作集 max 179.6MB；私有提交 max 115.6MB
    - GC：Gen0≤2，Gen1=1，Gen2=0
    - 句柄：836–846；托管堆：6.9–21.2MB
    - 统计分配：mean 0.09MB/s，max 1.78MB/s
  - 140 秒轮（69 个采样，约 474–490 个进程）：
    - 专用工作集：min 54.9 / mean 71.1 / max **83.2MB**（峰值出现在末段的 t≈130–140s，超过 0.2.00 记录的 69MB 和 80MB 观测线）
    - 工作集 max 188.1MB；私有提交 max 119.8MB
    - GC：Gen0=4，Gen1=1，Gen2=0
    - 句柄：833–857；托管堆：7.1–19.8MB
    - 统计分配：mean 0.34MB/s，max 10.53MB/s（t≈128s 一次 Gen0 从 2 升到 4 的回收附近出现单点尖峰，其余采样 ≤1.8MB/s；`[enum]` 140 行只有 1 行非零 76KB）
  - 说明：本轮与 0.2.00 相比进程数从约 444–450 涨到约 472–511（系统本身进程生灭），专用工作集峰值随之上移；Gen2 仍为 0、托管堆有界，按未发现泄漏处理。当日交替 A/B 用同一时段测 0.2.00 包也得到同样的峰值（83.1MB），见下条对照；因此不能把本轮 83.2MB 当作 0.2.01 相对 0.2.00 回归的证据。

- 同日交替 A/B 对照（2026-12-30 22:30 左右，用于判断“0.2.01 比 0.2.00 的 812ms/69MB 回落”是不是代码回归）：
  - 启动：0.2.00 包（12-07 生成的自包含 R2R）与 0.2.01 的 `publish/` 在当前机器状态下按 A→B→B→A 交替各 10 次（各先预热 1 次）；0.2.00 中位 **1817ms**（1653–2125），0.2.01 中位 **1805ms**（1670–2436）。同一时段两包没有差异，说明 1177ms 与 812ms 的差距来自机器状态（当时后台进程 474 个、存在长时间运行的高 CPU 后台），不是这几笔改动引入的回归；反过来看，0.2.00 包今天也测不到 812ms。
  - 内存：同一时段跑 0.2.00 包 60 秒 `--stats`（21 个采样，进程 471–478），专用工作集 min 52.8 / mean 78.2 / max **83.1MB**，比 12-06 记录的 69.0MB 上限抬高了约 14MB——抬高的原因是进程数与机器负载，不是 0.2.01 的代码。因此上文的 812ms、69MB 应视为 **0.2.00 在 12-06/12-29 低负载机器上的历史快照**：跨轮次对比只能作为参考，两个构建的高低要在同一时段同轮重测后再比；专用工作集峰值超过 80MB 只在本轮负载条件下成立，不能据此认定 0.2.01 回归。

- 0.2.00 历史基线（自包含发布包）：
  - 启动（2026-12-06，交流供电、热启动 10 次，真实进程数据）：774 / 847 / 832 / 812 / 836 / 826 / 805 / 774 / 782 / 805ms。
    - 第 1 次是冷启动（文件尚未进系统缓存）：2145ms，单独统计，不计入下面的中位数。
    - 剩余 9 次热启动：中位 **812ms**（min 774 / max 847）。10 次全含冷启动的中位数为 819ms，仅供参考。
  - 125+ 秒真实长跑（约 444–450 个进程）：专用工作集 min 51.5 / mean 64.0 / max **69.0MB**；工作集 max 163.4MB；私有提交 max 103.5MB；GC：Gen0=2，Gen1=1，Gen2=0；句柄 717–731；托管堆 6.7–21.1MB；统计分配 mean 0.13MB/s，max 0.66MB/s。
  - 双包对比（2026-12-29，同机各 10 次）：自包含 R2R 首个样本 1185ms、热启动中位 1092ms（1025–1148ms）；framework-dependent 首个样本 1205ms、热启动中位 1066ms（1061–1094ms）。
  - 历史对照：0.1.03（2026-11-26）剔除异常扫描后典型 800.5ms；0.1.01（2026-11-22）中位 813ms。

启动数字高低与本轮测量前是否有构建/编译活动、系统负载以及文件是否还在系统缓存里强相关，比较时请在同一台机器上按同一口径重测；不要跨轮次混算，也不要拿自包含包和 framework-dependent 包的结果拼成一组。

## 架构一句话

```
NtQuerySystemInformation(class 5) → 零分配 unsafe 解析
        → 不可变快照 + 原子交换
        → 稳定 ProcKey（PID + 创建时间）
        → O(n) 树展平 + ListView 虚拟化
        → 懒加载命令行 / 路径 / 用户名
```

关键取舍：

- 不用 WPF TreeView：虚拟化不可用，改用扁平可见行。
- 树形排序只排同级：父子始终相邻，避免“按 CPU 排序后父子不相邻”的界面歧义。
- 命令行/详情只在需要时读，LRU 缓存；采集热路径不碰 OpenProcess。
- 树杀按点击时的快照执行，之后新出生的后代不在本轮计划内。

模块划分、数据流、线程模型和分层约束见 [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)。

## 构建、测试、发布

```powershell
# 日常构建 + 测试工程构建 + 自包含 R2R 发布到 publish\
.\scripts\build.ps1

# 自检 + diag + 启动测量（测试工程自动构建）
.\scripts\check.ps1 -StartupRuns 10

# 加上树形/平铺选中、右键菜单、网络端口视图与搜索滚动 UI 自动化
.\scripts\check.ps1 -Ui -StartupRuns 3

# 干净发布包：自包含 R2R 与 framework-dependent 两个 staging 目录、zip 和 SHA256
# 版本默认取 csproj 的 <Version>；必须在干净提交上运行，可选跑 UI 回归
.\scripts\release.ps1 -Ui

# 本地快速迭代：跳过 selftest/diag/UI，产物名带 -untested；-AllowDirty 放行未提交改动
.\scripts\release.ps1 -SkipTests -AllowDirty
```

不依赖 WPF 的采集/解析代码在 `src\TaskMgrLite.Core` 类库，主程序通过 `ProjectReference` 引用；
测试工程只有一个控制台工程 `tests\TaskMgrLite.Tests\TaskMgrLite.Tests.csproj`，当前仍引用主程序，通过
`InternalsVisibleTo` 访问主程序和类库的内部实现；用例与断言是仓库自带的，不引入任何 NuGet 包。
它和主程序一样只支持 Windows x64，构建/运行需要 .NET 11 SDK（含 Desktop Runtime）。
`build.ps1` 只把主程序 publish 到 `publish\`，测试产物留在 `tests\...\bin\`，不会进入发布包。

`release.ps1` 先做两道门禁：`-Version` 必须与 csproj 的 `<Version>` 一致（不传就直接用 csproj 的值，发布工作流正是靠这一点保证 tag == csproj），工作区有未提交改动则列出文件并中止（`-AllowDirty` 仅供本地实验）。然后清空两个 staging 目录，分别生成 `TaskMgrLite-win-x64-<version>.zip`（自包含 R2R）和 `TaskMgrLite-win-x64-framework-dependent-<version>.zip`（不带运行时，不启用 ReadyToRun），构建并运行一次测试工程（覆盖 selftest 与非耗时 diag 检查），可选跑 UI 回归，删除 PDB/XML/logs，复制 README、docs 和所需声明，再为两个 zip 生成 `.sha256`。framework-dependent 包的 README 会明确要求安装匹配的 .NET 11 Windows Desktop Runtime。`-SkipTests` 只用于本地快速迭代：两个 zip 名都带 `-untested` 后缀、`VERSION.txt` 也标注，不能当正式发布包。

### 其它脚本

`check.ps1 -Ui` 会调用 `test-tree-flat-selection.ps1`、`test-context-menu.ps1`、`test-network-view.ps1`、`test-performance-settings.ps1` 四个 UIA 脚本，以及 `--diag-search`、`--diag-search-restore`、`--diag-search-empty` 三个搜索滚动诊断；下面这些没有接进 `check.ps1`，按需单独运行：

| 脚本 | 作用 | 需要桌面 | 产物 |
|---|---|---|---|
| `scripts/collect.ps1` | 一条命令跑完构建、N 次启动采样和一段 `--stats` 观测；`-SkipBuild` 跳过构建 | 是（会启动 GUI） | `artifacts\startup-results.csv`、`artifacts\last-startup.log`、`artifacts\stats.log`（已忽略） |
| `scripts/measure-startup.ps1` | 进程创建到首帧的启动耗时，默认真实数据 10 次，`-Fake` 测 400 行假数据；通过 `-Exe` 分别传入两种发布包的 exe | 是 | 仓库根目录 `startup-results.csv` 和 `last-startup.log`（均已忽略） |
| `scripts/run-stats.ps1` | 前台跑 `--stats`，每 2 秒输出一行资源数字 | 是（会开窗口） | 只输出到控制台；日志在 `%TEMP%\TaskMgrLite\run.log` |
| `scripts/build-mcp.ps1` | 发布本地 ShellMcp 服务 | 否 | `tools\ShellMcp\out\`（已忽略），并打印 exe 路径 |
| `tools/ShellMcp` | 最小 stdio MCP server，只暴露一个 `run` 工具，在指定根目录内执行 PowerShell | 否 | 无 |

## 开发规范

文件规模硬上限和“存量只能变小”的基线规则见 [docs/CODE_STANDARDS.md](docs/CODE_STANDARDS.md)。`scripts/check.ps1` 第一步和 CI 都会执行 `scripts/check-file-size.ps1`。提交信息的格式和类型见 [docs/COMMIT_CONVENTION.md](docs/COMMIT_CONVENTION.md)。

## 已知限制

- 0.2.00 基线（2026-12-30，`build.ps1`/`dist` 实测；0.2.01 走同一发布流程，以下为最近一次实测）自包含包约 137.7MB 解压、61.8MB zip，包含 WPF 运行时；framework-dependent 包约 0.47MB 解压、0.3MB zip（最终发布包还会附 README、LICENSE 与通知文件，体积略增），但要求目标机预装匹配的 .NET 11 Windows Desktop Runtime。两种包都没有安装器，也不是单文件，目的是保住冷启动。**2027-01-01 起自包含包默认启用复合 R2R，实测 157.7MB（+18.9MB），换取中位 −67.5ms 的启动时间；如需更小的包，用 `build.ps1 -NoComposite` 构建非复合版本（137.7MB）。**
- 二进制未签名，首次运行可能触发 Windows SmartScreen。
- Mica/圆角只在 Windows 11 生效；Windows 10 自动回退纯暗色。
- 受保护进程（PPL/系统进程）即使提权也可能无法读取路径或结束。
- 800ms 启动目标未达成：0.2.00 在低负载机器的热启动中位为 812ms；2026-12-30 同一时段交替 A/B 曾测得 0.2.00 包与启动专项前构建均在 1800ms 左右，说明机器状态会显著影响结果。启动专项最终同轮由 **1225.4ms** 降至 **1146.1ms**（约 6.5%），但仍高于 800ms，2 倍目标也未达成；不为几百毫秒引入常驻后台或伪造首帧口径。
- 树杀只覆盖点击时快照；点击后新出生的后代不在本轮计划内。已定设计基调（best-effort 杀树 + 杀后只读核验 + 发现遗漏才提示），尚未实现，见 BACKLOG.md。
- 列排序不是实时排序：内存/CPU 每秒变化后，需要重新点列头才会重排，平铺和树形都一样。树形下新出现的行（新进程、折叠或过滤后重新出现）按当前数值插入所在同级组，已有的行不动；列头箭头只表示当前排序条件。
- 命令行是懒加载的，不支持排序；点击“命令行”列头会提示，列头本身也做了弱化处理。
- 网络端口只在视图激活时按默认 2Hz（可自定义）轮询；只覆盖 TCP/UDP（无 RAW/ICMP），UDP 远程地址和状态显示“—”；owner 进程名从当前端口帧直接查询并按 `PID + 创建时间` 有界缓存，创建时间核验或路径读取失败时显示“Unknown”。
- 测试/诊断代码不随发布包分发，需在 Windows 上构建 `tests\TaskMgrLite.Tests` 后运行；主程序收到旧参数（含 `--diag-bench`）会以退出码 2 提示迁移；`--diag-search*` 系列仍保留在主程序内。
- 不提供 UIA 客户端语义（`AutomationPeer`/`AutomationProperties`）：现有键盘导航已覆盖核心可用性需求，完整 UIA 支持的内存开销收益比不划算，明确 Won't Fix（见 BACKLOG.md）。

## 许可证

Copyright 2026 jf200s

本项目采用 [Apache License 2.0](LICENSE) 授权，完整条款见仓库根目录的 `LICENSE`。

自包含发布包内含 .NET 运行时，其许可条款与第三方声明随包附带，见解压目录下的
`LICENSE.txt`（Microsoft .NET Library 许可）和 `ThirdPartyNotices.txt`。

