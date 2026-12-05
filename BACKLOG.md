# 下一轮候选清单（Backlog）

本文只保留仍未完成、需要决策或压测的项。已完成项从候选中移除：

- 折叠导致选中行消失时的选中态归属：Round 5 已完成（迁移到被折叠节点）。
- 提权重启保留搜索、折叠、视图模式和列排序：0.1.01 已完成。
- 命令行失败负缓存 30 秒 TTL：0.1.01 已完成。
- 端口从详情面板手动查询改为独立 2Hz 视图：2026-11-25 已完成。
- 兄弟节点稳定顺序：2026-12-05 已完成（默认按名称、PID 稳定排序，树形与平铺共用 `SortState`，见 CHANGELOG）。
- 5000+ 进程/端口下 `VisibleListSync` 性能基准：2026-12-06 已验证，无需重构（见下方“已验证项”）。
- 键盘导航（Home/End、PageUp/PageDown、首字母 type-ahead）：2026-12-06 已完成，见 CHANGELOG。UIA 语义部分未完成，见下方 #1。

## 总览

| # | 待办 | 来源 | 类型 | 建议顺序 |
|---|---|---|---|---|
| 1 | UIA 语义（AutomationPeer/Name/Level/ExpandCollapseState） | `docs/design/archive/design-round2.md` §11 第 4 条 | 可访问性 | 1 |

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


## 1. UIA 语义

**现状（2026-12-06 更新）**

键盘导航已完成：Home/End、PageUp/PageDown、首字母 type-ahead 都已实现（`Core/ListNavigation.cs`、`Core/TypeAheadMatcher.cs`、`Views/ProcessListKeyboardNavigation.cs`，见 CHANGELOG）。树形 Left/Right 折叠/展开此前已有。本条目范围收窄为仅剩的 UIA 层级语义——完整的 UIA 客户端语义仍未实现：进程行没有 `AutomationPeer`/`AutomationProperties`，UIA 客户端读不到 Name/Level/ExpandCollapseState；端口列头的自定义 `StackPanel` 的 UIA Name 仍为空。端口视图仍只有列头点击排序，没有键盘排序入口。

**可选方案**

- 为进程行补 `AutomationPeer` 或 `AutomationProperties`，让 UIA 能读到名称、层级和展开/折叠状态。
- 端口列头的自定义 `StackPanel` 目前 UIA Name 为空，需要补可访问名称或改用可聚合的 Header 模板。
- 端口视图补键盘排序入口（当前只有列头点击）。
- 不要求引入 WPF TreeView，继续保持扁平列表与虚拟化。

**注意事项**

不要为每一行创建重量级 Peer。Round 4 实测“Mica + 选中详情 + UIA 已附加”上限是 63.6MB，做 UIA 时需要复测。

**验收**

- UIA 客户端能读到 Name、Level、ExpandCollapseState。
- 500 行 + UIA 附加仍低于 80MB。
- `scripts/test-context-menu.ps1` 和 `scripts/test-network-view.ps1` 扩展出 UIA 用例。
- 工作量：M。

---

## 其它已知限制（暂不排期）

| 项 | 来源 | 说明 |
|---|---|---|
| 树杀只覆盖点击时快照 | `docs/design/archive/design-round3.md` §6 第 3 条 / README | 点击后新出生的后代不在本轮计划内；可考虑“再次结束树”或二次确认 |
| Toast 8 秒自动隐藏 | `docs/design/archive/design-round3.md` §6 第 4 条 | 失败详情需用户手动点开，不主动打断 |
| 搜索是 150ms 防抖 + `View.Refresh()` | `docs/design/archive/design-round3.md` §6 第 5 条 | 每次刷新遍历当前行，500 行可接受；万级进程需要增量索引 |
| 专用工作集 61→70.8MB 漂移 | `docs/design/design-refactor.md` 已知剩余 | 125 秒内仍低于 80MB，需要更长时间观察是否收敛 |
| 800ms 启动目标未达成 | `docs/design/design-refactor.md` / README | 0.1.03 交流供电热启动中位 844.5ms（典型 800.5ms），不为几十毫秒做未经验证的裁剪 |
| 强杀时可能丢日志尾部 | `docs/design/design-refactor.md` 已知剩余 | 正常关闭和致命异常会 `Flush` |
| 发布包 137MB、无安装器、未签名 | README | 自包含运行时换冷启动；首次运行可能触发 SmartScreen |
| PPL/系统进程即使提权也可能读不到、杀不掉 | README / `docs/design/archive/design-round4.md` | 属系统保护，不承诺绕过 |
| Mica 90% 暗色罩层偏弱 | `docs/design/archive/design-round4.md` §8 | 调低 alpha 需重新做文字对比度验收 |
| UIA 附加抬高辅助功能内存 | `docs/design/archive/design-round4.md` §8 | 63.6MB 上限仍低于 80MB，做键盘/UIA 时复测 |
| 右键菜单 UI 测试会移动鼠标、覆盖剪贴板 | `docs/design/archive/design-round4.md` §8 | 测试脚本会恢复，但运行期间不要操作桌面 |
| 端口表 owner 身份仍有残余错位窗口 | `docs/design/design-network-view.md`；2026-12-06 已缓解（`PortOwnerIdentity.Resolve`，见 CHANGELOG） | 已核验创建时间后才采用名字，大幅缩小了错位窗口；但核验依赖的是上一次 1Hz 进程快照缓存的创建时间，端口帧（2Hz）与进程快照之间仍有最多约 1 秒的时间差——若 PID 在这个窗口内被复用且新进程恰好通过了创建时间比对（理论上极小概率，两次创建时间精确相等），仍可能显示错的名字；查询失败或创建时间不一致时退回 Unknown，不会显示旧名字。重复 UDP 四元组仍会被合并。 |
| 端口视图 2Hz 长时间（10 分钟级）运行未单独验证 | `docs/design/design-network-view.md` | 352–450 端口已验虚拟化；5000 端口下的 `VisibleListSync.Apply` 性能已随 2026-12-06 基准一并验证（同一方法），10 分钟长跑仍未做 |

## 建议的下一轮切法

- 直接做 1（UIA 语义），同时补进程列头和端口列头的 UIA Name。
