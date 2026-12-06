using System.Windows.Threading;
using TaskMgrLite.Core;

namespace TaskMgrLite.ViewModels;

/// <summary>
/// --fake 压测用的假数据：造出 400 个固定的进程，并每秒随机改写其中若干行的 CPU / 内存。
///
/// 只负责造数和改数，不碰可见集合、节点表和视图——把行装进去是 <see cref="MainViewModel"/> 的事。
/// PID 是虚构的，绝不能拿去 OpenProcess；这里也不调用任何原生接口。
/// 随机数用固定种子，每次启动得到同一片森林。
/// </summary>
public sealed class FakeProcessData
{
    public const int Total = 400;
    public const int MutationsPerTick = 120;

    private static readonly string[] Names =
    {
        "chrome.exe", "Code.exe", "svchost.exe", "explorer.exe", "msedge.exe",
        "Teams.exe", "OUTLOOK.EXE", "conhost.exe", "SearchHost.exe", "RuntimeBroker.exe",
        "dwm.exe", "TaskMgrLite.exe", "python.exe", "node.exe", "git.exe",
        "WindowsTerminal.exe", "SnippingTool.exe", "OneDrive.exe", "MsMpEng.exe", "Audiodg.exe"
    };

    private readonly Random _random = new(42);

    private readonly DispatcherTimer _tick = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromSeconds(1)
    };

    /// <summary>状态栏用的说明。</summary>
    public string Description => $"假数据 {Total} 行 · 树形 · 每秒随机改写 {MutationsPerTick} 行属性（--fake）";

    /// <summary>生成整片森林：前 5 个是根，其余挂到稍早的某个进程下面。</summary>
    public (ProcessRowViewModel Row, NodeRef Node, NodeOrderValues Values)[] Build()
    {
        var items = new (ProcessRowViewModel Row, NodeRef Node, NodeOrderValues Values)[Total];

        for (int i = 0; i < Total; i++)
        {
            string name = Names[_random.Next(Names.Length)];
            uint pid = (uint)(1000 + i * 4);

            int parentIndex = i < 5 ? -1 : Math.Max(0, i - _random.Next(1, 6));
            uint parentPid = parentIndex < 0 ? 0u : (uint)(1000 + parentIndex * 4);

            long createTime = DateTime.UtcNow.Ticks + i;

            var row = new ProcessRowViewModel(
                pid, parentPid, name, 0, createTime, DateTime.Now.AddMinutes(-i))
            {
                CpuPercent = Math.Round(_random.NextDouble() * 8.0, 1),
                MemoryMb = Math.Round(8 + _random.NextDouble() * 420, 1),
                HandleCount = (uint)_random.Next(40, 1800),
                CommandLine = $"\"C:\\Program Files\\{name}\" --spike-id {i}",
                ImagePath = $@"C:\Fake\{name}",
                UserName = Environment.UserName
            };

            items[i] = (row, new NodeRef(new ProcKey(pid, createTime), parentPid),
                new NodeOrderValues(name, row.CpuPercent, row.MemoryMb, row.HandleCount));
        }

        return items;
    }

    /// <summary>
    /// 启动每秒一次的改写，直到 <see cref="StopMutating"/>。
    /// visibleRows 每次取当前可见行：改写只落在看得见的行上，压到的才是真实的刷新路径。
    /// </summary>
    public void StartMutating(Func<IList<ProcessRowViewModel>> visibleRows)
    {
        _tick.Tick += (_, _) => Mutate(visibleRows());
        _tick.Start();
    }

    public void StopMutating() => _tick.Stop();

    private void Mutate(IList<ProcessRowViewModel> rows)
    {
        if (rows.Count == 0) return;

        int updates = Math.Min(MutationsPerTick, rows.Count);

        for (int i = 0; i < updates; i++)
        {
            ProcessRowViewModel row = rows[_random.Next(rows.Count)];
            row.CpuPercent = Math.Round(_random.NextDouble() * 12.0, 1);
            row.MemoryMb = Math.Max(0.5, Math.Round(row.MemoryMb + (_random.NextDouble() - 0.5) * 3, 1));
        }
    }
}
