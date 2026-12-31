# 设计文档索引

## 现行

- 当前架构与行为以 [docs/ARCHITECTURE.md](../ARCHITECTURE.md)、源码和 [README.md](../../README.md) 为准。

## 历史记录（已过时，不再代表当前实现）

- [design-network-view.md](design-network-view.md)：独立网络端口视图、2Hz 轮询、Diff 与 UI 接入；文件头声明为 2026-11-25 历史记录，接口草案、名称反查与状态数字已过期。
- [design-refactor.md](design-refactor.md)：Round 0–5 后的架构审查、数据诚实度与已知剩余；2026-11-26 历史记录，自检条数、性能数字与部分路径已过期。

## 历史归档

以下文档保留为历史设计记录，不再代表当前实现：

- [design-round0.md](archive/design-round0.md)
- [design-round2.md](archive/design-round2.md)
- [design-round3.md](archive/design-round3.md)
- [design-round4.md](archive/design-round4.md)
- [design-round5.md](archive/design-round5.md)
- [design-network-ports.md](archive/design-network-ports.md)：旧的详情面板单进程端口查询，已被独立视图取代。
- [perf-api-selection.md](../perf-api-selection.md)：2026-11-26 的性能监控 API 选型调研；GPU 部分（占用率 N/A、本进程显存）已被 0.1.05 的 DXCore 实现取代。
