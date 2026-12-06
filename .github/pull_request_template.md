## 变更

<!-- 说明改了什么、为什么改。 -->

- [ ] 修改后超过 500 行的手写源文件，已在上面写明原因和后续拆分条件（没有则忽略）

## 验证

- [ ] `dotnet build src/TaskMgrLite/TaskMgrLite.csproj -c Release`：0 warning / 0 error
- [ ] `dotnet build tests/TaskMgrLite.Tests/TaskMgrLite.Tests.csproj -c Release`：0 warning / 0 error
- [ ] 测试工程 `--selftest` 全绿
- [ ] 相关 diag / UI 回归已跑
- [ ] 涉及采集或渲染热路径时，分配/启动/内存指标未回退
- [ ] 说明里写了基线提交和合入方式（快进或 squash）

## 风险与回退

<!-- 已知取舍、未覆盖场景、如何回退。 -->
