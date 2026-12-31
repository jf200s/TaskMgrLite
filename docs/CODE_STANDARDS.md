# 文件规模与精简标准

目标：阻止新的“巨型文件”出现，让存量超标文件只能缩小、不能继续变大，并且不留下没人用的代码和重复维护的事实。

## 硬上限

行数按原始文件行数计算（包含空行和注释），由 `scripts/check-file-size.ps1` 强制执行。

| 类型 | 范围 | 硬上限 |
|---|---|---:|
| 生产 C# | `src/**/*.cs` | **600 行** |
| 测试 C# | `tests/**/*.cs`（`SelfTest*.cs`） | **800 行** |
| 测试 C# | `tests/**/*.cs`（其余） | **600 行** |
| XAML | `src/**/*.xaml` | **500 行** |
| PowerShell | `scripts/**/*.ps1` | **600 行** |
| Markdown | 根目录文档与 `docs/**/*.md`（归档除外） | **600 行** |
| 工具 C# | `tools/**/*.cs` | **600 行** |

`docs/design/archive/**` 是历史记录，不纳入硬上限；归档文件不再继续扩写。

硬上限之下还有两个不进脚本的检查点，评审时看：

- 超过 300 行：检查是否混入了多个职责，能局部收敛就不新增文件。
- 超过 500 行：改动它时在 PR 说明里写清原因和后续拆分条件。

这些阈值都是防止失控的检查点，不是要凑的数字：不为了压行数而压缩格式、删掉必要的错误处理，或改用难读的写法（例如为了省一行 `using` 而写全限定名）。

## 存量棘轮

当前超标文件和各自的允许行数以 `tools/file-size-baseline.txt` 为唯一来源，本文不再抄录基线数字。

规则：

1. 基线内文件不得超过登记行数；**只能变小，不能变大**。改动需要净增行时，先从该文件抽出一块职责，不要靠压缩写法腾行数。
2. 文件缩小后，应同步下调基线数字；降到硬上限以内时，直接从基线删除。
3. 新增文件不得通过加基线绕过检查。只有“已存在且难以一次性拆完”的文件才允许进入基线。
4. 新增基线项必须在 PR 说明里写清为什么不能立即拆分、下一步怎么拆。

## 什么时候必须拆

出现以下任一情况，优先拆文件，而不是继续加代码：

- 新增一个独立职责（采集、缓存、UI 编排、数据转换等）导致文件接近硬上限。
- 一个文件同时出现“数据层 + UI 层”或“两个以上可以独立测试的状态机”。
- XAML 里出现第二个独立视图、第二套列表或第二组工具栏。
- 测试文件开始按完全不同的领域堆积用例（树、端口、快照各自应独立）。
- 文件需要 `partial` 才能继续维护。`partial` 是拆分结果，不是逃避上限的手段。

## 拆分规则

- 一个文件围绕一个主要类型，文件名与它一致；与它强关联的小类型（枚举、记录、只服务于它的辅助静态类）可以同文件，不为每个小类型单开文件。
- `partial` 只允许三种用途：
  1. 测试套件按领域物理拆分（`SelfTest.Tree.cs` 等）；
  2. 极强耦合、无法独立成类型的实现细节，且文件名必须是 `Type.Part.cs`；
  3. 窗口/视图层按职责拆分 code-behind（`MainWindow.xaml.cs`、`MainWindow.Navigation.cs`、`MainWindow.ListInteraction.cs`、`MainWindow.ProcessActions.cs`、`MainWindow.StartupColumns.cs`），XAML handler 名与窗口字段保持在同一 partial 类型。
- UI 代码：一个 `UserControl` 一个视图文件；共享样式放 `Themes/`；code-behind 只做控件事件接线，不写数据逻辑。
- 纯逻辑优先放 `src/TaskMgrLite.Core/`，可被测试工程覆盖；UI 只做绑定、Diff 和调度。
- `src/TaskMgrLite.Core/` 不得引用 UI 类型（`System.Windows*`、`System.Xaml`、`ViewModels/`、`Views/`、`MainWindow`、`App`），由测试工程 `--selftest` 的反射检查守卫（`SelfTest.Architecture.cs`）。
- 文件数量本身不是目标：职责清楚时多几个文件可以接受，但不要为了“一类型一文件”拆出只有几行的文件；也不以“少几个文件”为目标。

## 精简规则

- 不新增没有调用方的公共成员（类型、方法、属性、常量）。需要时再加，删除时连同它的自检一起删。
- 同一事实只在一处维护，其它地方引用而不是复制。必须保持单一来源的有：
  - 文件规模基线：`tools/file-size-baseline.txt`。
  - 版本号：csproj 的 `<Version>`，tag 和 `release.ps1 -Version` 都必须与它一致。
  - 自检用例：`tests/TaskMgrLite.Tests` 内 `SelfTest.cs` 的注册列表，文档不手写条数。
  - 性能数字：CHANGELOG 的“验证”记录，README 引用时带版本号。

## 检查方式

本地：

```powershell
.\scripts\check-file-size.ps1
```

它会输出每个超标文件及当前行数，失败时退出码非 0。`scripts/check.ps1` 已把它作为第一步，CI 也会在 build 前执行。

手动查看当前最大文件：

```powershell
Get-ChildItem src -Recurse -File -Include *.cs,*.xaml |
  Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' } |
  ForEach-Object {
    [pscustomobject]@{
      Lines = [IO.File]::ReadAllLines($_.FullName).Count
      Path  = $_.FullName.Substring((Get-Location).Path.Length + 1)
    }
  } | Sort-Object Lines -Descending | Select-Object -First 15
```
