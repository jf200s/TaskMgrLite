using System.Windows.Threading;
using TaskMgrLite.Core;

namespace TaskMgrLite.ViewModels;

/// <summary>
/// 选中行的详情懒加载：命令行、镜像路径、用户名。
///
/// 从 MainViewModel 抽出来，是因为它有自己的线程模型（两个串行后台 worker + 缓存），
/// 主 VM 只关心“选中变了就请求一次”。假数据行不读真实句柄，这里统一挡掉。
/// </summary>
public sealed class RowDetailsLoader : IDisposable
{
    private readonly CommandLineService _commandLines;
    private readonly ProcessDetailsService _details;
    private readonly ProcessRowTable _table;
    private readonly bool _useRealData;

    public RowDetailsLoader(Dispatcher dispatcher, ProcessRowTable table, bool useRealData)
    {
        _table = table;
        _useRealData = useRealData;

        // 行被删除后服务回调必须丢弃结果；表是这两条判定的唯一来源。
        _commandLines = new CommandLineService(dispatcher, table.Contains, OnCommandLineResolved);
        _details = new ProcessDetailsService(dispatcher, table.Contains, OnDetailsResolved);
    }

    /// <summary>选中行变化时调用：只请求真实存在且允许读原生的 key，并放“读取中”占位。</summary>
    public void Request(ProcessRowViewModel row)
    {
        ProcKey key = row.KeyStruct;
        if (!_useRealData || !_table.Contains(key)) return;

        // 选中是唯一的详情触发点：命令行走已有服务，路径/用户走详情服务。
        _commandLines.Request(key);
        _details.Request(key);

        if (string.IsNullOrEmpty(row.CommandLine))
            row.CommandLine = "读取中…";

        if (string.IsNullOrEmpty(row.ImagePath))
            row.ImagePath = "读取中…";

        if (string.IsNullOrEmpty(row.UserName))
            row.UserName = "读取中…";
    }

    /// <summary>行进入可视区时补一次命令行请求。缓存命中会同步回填。</summary>
    public void RequestCommandLine(ProcessRowViewModel row)
    {
        if (!_useRealData) return;
        _commandLines.Request(row.KeyStruct);
    }

    /// <summary>
    /// “打开文件所在位置 / 复制路径”用。优先缓存；没有就后台读一次并回填。
    /// 详情面板的常规加载走 ProcessDetailsService，不会在 1Hz 路径上调用这里。
    /// </summary>
    public async Task<ProcessDetailsResult> GetDetailsAsync(ProcessRowViewModel row)
    {
        ProcKey key = row.KeyStruct;

        if (!_useRealData)
        {
            return new ProcessDetailsResult(
                string.IsNullOrEmpty(row.ImagePath) ? null : row.ImagePath,
                ProcessInfoStatus.Ok,
                string.IsNullOrEmpty(row.UserName) ? null : row.UserName,
                ProcessInfoStatus.Ok);
        }

        if (!_table.Contains(key))
            return new ProcessDetailsResult(null, ProcessInfoStatus.Exited, null, ProcessInfoStatus.Exited);

        if (_details.TryGetCached(key, out ProcessDetailsResult cached))
            return cached;

        ProcessDetailsResult result = await Task.Run(() => ProcessDetailsReader.Read(key));
        _details.Remember(key, result);
        return result;
    }

    /// <summary>进程退出 / PID 复用后清两个服务的缓存。</summary>
    public void Forget(ProcKey key)
    {
        _commandLines.Forget(key);
        _details.Forget(key);
    }

    private void OnCommandLineResolved(ProcKey key, CommandLineResult result)
    {
        if (!_table.TryGet(key, out ProcessRowViewModel row))
            return;

        row.CommandLine = result.IsOk && string.IsNullOrEmpty(result.Text)
            ? "（空）"
            : result.DisplayText;
    }

    private void OnDetailsResolved(ProcKey key, ProcessDetailsResult result)
    {
        if (_table.TryGet(key, out ProcessRowViewModel row))
        {
            row.ImagePath = result.PathDisplay;
            row.UserName = result.UserDisplay;
        }
    }

    public void Dispose()
    {
        _commandLines.Dispose();
        _details.Dispose();
    }
}
