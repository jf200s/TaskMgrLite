# 下一轮候选清单（Backlog）

本文只保留仍未完成、需要决策或压测的项（Won't Fix 项除外，见下方“已关闭”）。已完成项从候选中移除：

- 折叠导致选中行消失时的选中态归属：Round 5 已完成（迁移到被折叠节点）。
- 提权重启保留搜索、折叠、视图模式和列排序：0.1.01 已完成。
- 命令行失败负缓存 30 秒 TTL：0.1.01 已完成。
- 端口从详情面板手动查询改为独立 2Hz 视图：2026-11-25 已完成。
- 兄弟节点稳定顺序：2026-12-05 已完成（默认按名称、PID 稳定排序，树形与平铺共用 `SortState`，见 CHANGELOG）。
- 5000+ 进程/端口下 `VisibleListSync` 性能基准：2026-12-06 已验证，无需重构（见下方“已验证项”）。
- 键盘导航（Home/End、PageUp/PageDown、首字母 type-ahead）：2026-12-06 已完成，见 CHANGELOG。UIA 语义：2026-12-06 标记 Won't Fix，见下方“已关闭”。
- 端口 owner 当前帧身份解析：2026-12-29 已完成。每轮验证创建时间，名称按 `PID + CreateTime` 有界缓存，仅新 PID 或 PID 复用时读路径，并记录查询耗时。
- 端口与磁盘原生结构合成测试：2026-12-29 已完成，覆盖 TCP4/TCP6/UDP4/UDP6、截断表和磁盘读写字段偏移。
- 性能页统一顶层导航状态：2026-12-29 已完成，`MainSection` 现在包含 `Performance`。
- 发布矩阵：2026-12-29 已完成，发布脚本同时生成自包含 R2R 与 framework-dependent 包，并为两者生成 SHA256。
- 文件描述加载：2026-12-29 已完成，无搜索时只做 48 项有限预热，搜索生效后再加载当前进程集合。
- `MainWindow.xaml.cs` 职责拆分：2026-12-29 已完成，导航、进程操作和列表交互分别位于 partial 文件。

## 总览

当前没有待排期项。

---

## 已验证项（无需重构）

### 5000+ 进程时 `VisibleListSync` 最坏 O(n²)

**结论（2026-12-06）：已验证，性能符合预期，不重构。**

用 `--diag-bench`（`Core/ListSyncBenchmark.cs`）构造 5000 个稳定 key，对同一个 5000 行目标每轮整体打乱顺序（不增删，强制走最坏情形的逐条 `RemoveAt`/`Insert` 路径，不触发 `bulkThreshold` 的整体 Reset），跑 200 次取分布：

```
VisibleListSync full-shuffle diff: nodes=5000 iterations=200
latency   p50=8.706ms  p99=15.293ms  max=15.408ms
allocation total=21.9KB  avg/iter=0.1KB  max-single-iter=0.2KB
```

- p99 15.3ms，低于验收线 50ms，且落在一帧（16.7ms @60Hz）以内，不会造成肉眼可感知的卡顿。
- 分配量级是 KB 级（每次 0.1KB），远低于“几十 MB”的风险预期，不会引发 GC 抖动。
- 原来的理论担忧（完全逆序时 O(n²)）在真实的全乱序场景下没有体现成可感知的问题；5000 是当前合理的进程规模上限的数倍余量。

**决定**：不改 `VisibleListSync` 的实现（不引入 key→index 字典、最长递增子序列等重构）。压测代码保留在 `--diag-bench`，作为未来需要时的回归工具。端口视图的 2Hz Diff 走的是同一个 `VisibleListSync.Apply`，上面的结果同样适用，不再单独排期。

---

## 已关闭（Won't Fix）

### UIA 语义（AutomationPeer/Name/Level/ExpandCollapseState）

**结论（2026-12-06）：Won't Fix。**

现有键盘导航已满足核心需求：Home/End、PageUp/PageDown、首字母 type-ahead 都已实现（`Core/ListNavigation.cs`、`Core/TypeAheadMatcher.cs`、`Views/ProcessListKeyboardNavigation.cs`，见 CHANGELOG），加上此前已有的树形 Left/Right 折叠/展开，纯键盘已能完成选择、滚动定位、按名称跳转。引入完整的 UIA 客户端语义（为进程行补 `AutomationPeer`/`AutomationProperties`，让 Name/Level/ExpandCollapseState 对 UIA 客户端可读）会增加不必要的内存开销——Round 4 实测“Mica + 选中详情 + UIA 已附加”上限是 63.6MB，高于不附加 UIA 时的基线——而对日常使用场景的收益极低。

**不做的范围**：进程行 `AutomationPeer`/`AutomationProperties`；端口列头自定义 `StackPanel` 的 UIA Name；端口视图键盘排序入口。

如果以后出现屏幕阅读器等辅助技术用户的具体需求，应重新评估，而不是现在预先投入。

---

## 其它已知限制（暂不排期）

| 项 | 来源 | 说明 |
|---|---|---|
| 树杀只覆盖点击时快照 | `docs/design/archive/design-round3.md` §6 第 3 条 / README；2026-12-06 已定基调，见下方“设计决策” | 点击后新出生的后代不在本轮计划内；行为基调已定（best-effort + 杀后只读核验提示），尚未实现 |
| Toast 8 秒自动隐藏 | `docs/design/archive/design-round3.md` §6 第 4 条 | 失败详情需用户手动点开，不主动打断 |
| 搜索是 150ms 防抖 + `View.Refresh()` | `docs/design/archive/design-round3.md` §6 第 5 条 | 每次刷新遍历当前行，500 行可接受；万级进程需要增量索引 |
| 专用工作集 61→70.8MB 漂移 | `docs/design/design-refactor.md` 已知剩余 | 125 秒内仍低于 80MB，需要更长时间观察是否收敛 |
| 800ms 启动目标未达成 | `docs/design/design-refactor.md` / README | 0.1.03 交流供电热启动中位 844.5ms（典型 800.5ms），不为几十毫秒做未经验证的裁剪 |
| 强杀时可能丢日志尾部 | `docs/design/design-refactor.md` 已知剩余 | 正常关闭和致命异常会 `Flush` |
| 自包含发布包约 138.1MB、无安装器、未签名 | README | 本轮自包含包为 138.1MB 解压、62.0MB zip，同时提供约 0.8MB 解压的 framework-dependent 包；首次运行可能触发 SmartScreen |
| PPL/系统进程即使提权也可能读不到、杀不掉 | README / `docs/design/archive/design-round4.md` | 属系统保护，不承诺绕过 |
| Mica 90% 暗色罩层偏弱 | `docs/design/archive/design-round4.md` §8 | 调低 alpha 需重新做文字对比度验收 |
| UIA 附加抬高辅助功能内存 | `docs/design/archive/design-round4.md` §8 | 63.6MB 上限仍低于 80MB，做键盘/UIA 时复测 |
| 右键菜单 UI 测试会移动鼠标、覆盖剪贴板 | `docs/design/archive/design-round4.md` §8 | 测试脚本会恢复，但运行期间不要操作桌面 |
| 端口表 owner 身份解析 | `docs/ARCHITECTURE.md` §9；2026-12-29 已完成 | 当前端口帧每轮查询创建时间，名称按 `PID + CreateTime` 有界缓存；新 PID 或 PID 复用时才读取路径，查询失败移除旧值并显示 Unknown。重复 UDP 四元组仍会被合并。 |
| 端口视图 2Hz 长时间（10 分钟级）运行未单独验证 | `docs/design/design-network-view.md` | 352–450 端口已验虚拟化；5000 端口下的 `VisibleListSync.Apply` 性能已随 2026-12-06 基准一并验证（同一方法），10 分钟长跑仍未做 |

### 树杀只覆盖点击时快照——设计决策（已定，未实现）

**基调**：best-effort 杀树 + 杀后只读核验 + 发现遗漏才提示，不自动重杀。杀树的执行机制本身不变（仍是点击时的单次快照 → 一次性 `KillMany`），不引入“杀到干净为止”的循环重试；核验是附加在现有流程上的只读层，不改变 `TryCollectSubtreePostOrder` / `KillMany` 本身的实现。

**触发条件**（何时跑这次只读核验）：

- 仅 `tree: true` 时触发——单进程结束（`tree: false`）没有子树竞态窗口，不需要核验。
- 计划里至少有一个 `Success` 才触发——全部是 `AccessDenied`/`AlreadyExited`/`Failed` 时，“有没有漏杀的孩子”这个问题不成立，跳过。
- 核验必须使用比杀戮计划更新的一次快照，不能用生成计划时的那份旧快照验证自己。采集是 1Hz，核验天然有最多约 1 秒的延迟，这是预期行为，不是 bug。

**核验范围**（只读，不涉及二次执行）：

- 在最新快照中存活、父 PID 属于计划中 `Success` 集合、且**不在原计划 `ProcKey` 集合中**的进程，都算作幸存者。
  - 注意：幸存者的判定**不**要求其创建时间晚于计划生成时刻——计划用的是最近一次 1Hz 快照，点击时快照本身可能已经旧了最多约 1 秒；这 1 秒窗口内 fork 出来、但没被快照捕获进计划的进程，创建时间可能早于计划生成，但同样是漏杀，必须纳入核验范围。
  - 创建时间核验只用于**防 PID 复用误判**（确认“父 PID”这个值此刻对应的确实是计划里那个已死进程，没被系统复用给无关新进程），不作为“是否算幸存者”的判定条件（同 `PortOwnerIdentity.Resolve` 已经建立的防复用模式）。

**提示行为**：

- 仅发现幸存者时提示，核验干净时保持沉默，不在现有“成功 N / 失败 N” Toast 上加噪音。
- 提示是非阻塞的事后报告，不打断用户操作流。
- 提示带“重试”动作。**重试 = 以幸存者为根，重新走一次完整的“快照 → 计划 → KillMany → 核验”流程**，不是只对列出的幸存者 PID 再 `TerminateProcess` 一次——幸存者在等待期间可能又 fork 了新进程，只杀列出的 PID 会重新引入同样的竞态。
- 核验是异步的（最多等约 1 秒的新快照），这期间用户可能已经发起新的杀树操作或切走视图。如果用户在核验等待期间对同一子树发起新的杀树操作，旧核验应取消或与新操作合并，不重复提示；具体合并/取消策略留到实现时定。

**明确不做**：

- 不做自动重试循环，不追求“保证杀干净”——如果目标进程 fork 速度快于用户点重试的速度，这是接受的边界，不继续追。
- 不改变 `KillMany` 本身的执行顺序或原子性。
- 核验算法的具体实现、UI 提示样式都留到动代码时再定。

## 建议的下一轮切法

当前没有待排期项；UIA 语义已标记 Won't Fix。下一轮可从“其它已知限制”表中挑选，或等待新的使用反馈。
