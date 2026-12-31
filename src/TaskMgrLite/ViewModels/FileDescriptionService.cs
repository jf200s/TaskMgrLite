using System.Collections.Concurrent;
using System.Windows.Threading;
using TaskMgrLite.Core;

namespace TaskMgrLite.ViewModels;

/// <summary>
/// 文件描述的后台懒加载缓存：给搜索框提供“文件描述”匹配数据。
/// 线程模型与 ProcessDetailsService 一致：_cache / _pending / Dispatcher 回调全在 UI 线程；
/// worker 只读进程路径和版本资源，绝不碰行表或视图，_pathCache 也只归 worker 独占。
/// </summary>
public sealed class FileDescriptionService : IDisposable
{
    private const int KeyCacheCapacity = 2048;
    private const int PathCacheCapacity = 512;
    private const int QueueCapacity = 1024;
    private const int WarmupCount = 48;
    private const long ErrorLogIntervalMs = 5_000;

    private readonly Dispatcher _dispatcher;
    private readonly Func<ProcKey, bool> _isAlive;
    private readonly Action _onDescriptionsChanged;

    // 以下三个只在 UI 线程访问，不加锁。缓存 null 代表已查过但无可用描述（含负结果），用 TryGet 区分未查。
    private readonly LruCache<ProcKey, string?> _cache = new(KeyCacheCapacity);
    private readonly HashSet<ProcKey> _pending = new();
    private bool _refreshQueued;

    private readonly BlockingCollection<ProcKey> _queue =
        new(new ConcurrentQueue<ProcKey>(), QueueCapacity);

    // 只在 worker 线程访问（内部 LruCache 非线程安全）。
    private readonly FileDescriptionCache _pathCache = new(PathCacheCapacity);

    private readonly Thread _worker;
    private volatile bool _disposed;
    private bool _warmupQueued;
    private long _lastErrorLogMs;

    public FileDescriptionService(
        Dispatcher dispatcher,
        Func<ProcKey, bool> isAlive,
        Action onDescriptionsChanged)
    {
        _dispatcher = dispatcher;
        _isAlive = isAlive;
        _onDescriptionsChanged = onDescriptionsChanged;

        _worker = new Thread(WorkerLoop)
        {
            IsBackground = true,
            Name = "TaskMgrLite.FileDesc",
            Priority = ThreadPriority.BelowNormal
        };
        _worker.Start();
    }

    /// <summary>
    /// 无搜索时只做一次有限预热。搜索已经生效时覆盖本轮全部进程，保证新进程也能参与
    /// 文件描述匹配。缓存和 pending 集合负责去重。
    /// </summary>
    public void EnqueueFromSnapshot(ProcessSample[] buffer, int count, bool searchActive)
    {
        if (_disposed) return;

        int limit = count;
        if (!searchActive)
        {
            if (_warmupQueued) return;
            _warmupQueued = true;
            limit = Math.Min(count, WarmupCount);
        }

        for (int i = 0; i < limit; i++)
            Enqueue(new ProcKey(buffer[i].Pid, buffer[i].CreateTime));
    }

    /// <summary>首帧后的空闲预热：仍只取前 48 项，不与真实数据首帧争用磁盘和 CPU。</summary>
    public void EnqueueWarmupFromNodes(NodeRef[] nodes, int count)
    {
        if (_disposed || _warmupQueued) return;

        _warmupQueued = true;
        int limit = Math.Min(count, WarmupCount);
        for (int i = 0; i < limit; i++)
            Enqueue(nodes[i].Key);
    }

    /// <summary>搜索词真正应用后，把当前进程集合加入队列，之后由快照补充新进程。</summary>
    public void EnqueueFromNodes(NodeRef[] nodes, int count)
    {
        if (_disposed) return;

        for (int i = 0; i < count; i++)
            Enqueue(nodes[i].Key);
    }

    private void Enqueue(ProcKey key)
    {
        if (key.Pid == 0 || _cache.TryGet(key, out _)) return;

        if (_pending.Add(key) && !_queue.TryAdd(key))
            _pending.Remove(key);
    }

    /// <summary>UI 线程读取已解析的文件描述；未加载或无描述返回 null。非搜索列绑定属性，不写进行对象。</summary>
    public string? GetDescription(ProcKey key) =>
        _cache.TryGet(key, out string? description) ? description : null;

    public void Forget(ProcKey key)
    {
        _cache.Remove(key);
        _pending.Remove(key);
    }

    private void WorkerLoop()
    {
        foreach (ProcKey key in _queue.GetConsumingEnumerable())
        {
            if (_disposed) break;

            string? description;
            try
            {
                description = _pathCache.Resolve(
                    key, FileDescriptionReader.TryGetPath, FileDescriptionReader.ReadVersionDescription);
            }
            catch (Exception ex)
            {
                LogReadFailure(key, ex);
                description = null;
            }

            try
            {
                _dispatcher.BeginInvoke(
                    DispatcherPriority.Background,
                    new Action(() => Complete(key, description)));
            }
            catch
            {
                break;
            }
        }
    }

    private void LogReadFailure(ProcKey key, Exception ex)
    {
        long now = Environment.TickCount64;
        if (now - _lastErrorLogMs < ErrorLogIntervalMs) return;

        _lastErrorLogMs = now;
        Log.WriteLine($"[filedesc] read failed pid={key.Pid} type={ex.GetType().Name} msg={ex.Message}");
    }

    private void Complete(ProcKey key, string? description)
    {
        _pending.Remove(key);

        // 行已退出或 PID 已复用时不写入：_isAlive 按 (PID, CreateTime) 校验当前行表。
        if (_disposed || !_isAlive(key)) return;

        _cache.Set(key, description);

        // 只有非空描述才可能让原本不匹配的行变得匹配；合并一批结果只回调一次 UI 过滤刷新。
        if (description is not null && !_refreshQueued)
        {
            _refreshQueued = true;
            try
            {
                _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(NotifyChanged));
            }
            catch
            {
                _refreshQueued = false;
            }
        }
    }

    private void NotifyChanged()
    {
        _refreshQueued = false;
        if (!_disposed) _onDescriptionsChanged();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { _queue.CompleteAdding(); } catch { }

        if (_worker.IsAlive)
            _worker.Join(500);

        if (!_worker.IsAlive)
        {
            try { _queue.Dispose(); } catch { }
        }
    }
}
