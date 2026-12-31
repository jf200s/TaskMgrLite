namespace TaskMgrLite.Core;

/// <summary>
/// 已知进程的创建时间 + 显示名，用于核验端口 owner PID 的身份。
/// </summary>
public readonly record struct ProcessIdentitySample(long CreateTime, string Name);

/// <summary>
/// 端口 owner 身份解析入口。Resolve 是保留给旧快照调用方的兼容方法，
/// 按已知进程快照核验创建时间；生产端口轮询使用 ResolveCurrent，直接从
/// 当前端口帧收集 PID，每轮核验创建时间，并在 PID 首次出现或被复用时读取名称。
/// 查询失败或创建时间不匹配都不返回名字，调用方的 Unknown/System 兜底会接管。
///
/// 纯函数：OS 查询通过委托注入，--selftest 不需要真实进程即可覆盖
/// 全部分支，与 CommandLineReader.GrowBuffer 的测试口子是同一种写法。
/// </summary>
public static class PortOwnerIdentity
{
    public delegate bool TryGetCreateTime(uint pid, out long createTime);

    public delegate bool TryGetIdentity(uint pid, out ProcessIdentitySample identity);

    /// <summary>从进程快照提取 PID → (创建时间, 显示名) 身份表，供 Resolve 兼容入口核验 PID 复用。</summary>
    public static Dictionary<uint, ProcessIdentitySample> CaptureKnownProcesses(ProcessSnapshot snapshot)
    {
        var map = new Dictionary<uint, ProcessIdentitySample>(snapshot.Count);
        ProcessSample[] buffer = snapshot.Buffer;

        for (int i = 0; i < snapshot.Count; i++)
            map[buffer[i].Pid] = new ProcessIdentitySample(buffer[i].CreateTime, buffer[i].Name);

        return map;
    }

    /// <summary>
    /// 解析 entries 里出现的全部 owner PID。同一 PID 在 entries 里出现多次
    /// 时，queryLiveCreateTime 只对它调用一次——用一个去重集合先收集，
    /// 再逐个查询。
    /// </summary>
    public static Dictionary<uint, string> Resolve(
        IReadOnlyList<PortEntry> entries,
        IReadOnlyDictionary<uint, ProcessIdentitySample> knownProcesses,
        TryGetCreateTime queryLiveCreateTime)
    {
        var pids = new HashSet<uint>();
        for (int i = 0; i < entries.Count; i++)
            pids.Add(entries[i].Pid);

        var result = new Dictionary<uint, string>(pids.Count);

        foreach (uint pid in pids)
        {
            if (pid == 0 || pid == 4)
                continue;

            if (!knownProcesses.TryGetValue(pid, out ProcessIdentitySample known))
                continue;

            if (!queryLiveCreateTime(pid, out long liveCreateTime))
                continue;   // 查询失败（通常是进程已退出）：不采用，走 Unknown 兜底

            if (liveCreateTime != known.CreateTime)
                continue;   // PID 已被复用：不能把旧快照里的名字安在新进程上

            result[pid] = known.Name;
        }

        return result;
    }

    /// <summary>
    /// 从当前端口帧中的 owner PID 查询身份。创建时间每轮验证，名称只在 PID 首次出现
    /// 或创建时间变化时读取，不依赖进程管线上一秒发布的身份快照。
    /// </summary>
    public static Dictionary<uint, string> ResolveCurrent(
        IReadOnlyList<PortEntry> entries,
        PortOwnerIdentityCache cache,
        TryGetCreateTime queryLiveCreateTime,
        TryGetIdentity queryLiveIdentity,
        out int distinctOwnerCount,
        out int createTimeQueryCount,
        out int identityQueryCount,
        out int cacheHitCount)
    {
        return cache.Resolve(
            entries,
            queryLiveCreateTime,
            queryLiveIdentity,
            out distinctOwnerCount,
            out createTimeQueryCount,
            out identityQueryCount,
            out cacheHitCount);
    }
}

/// <summary>
/// 有界的端口 owner 身份缓存。PID 每轮只验证创建时间，只有首次出现或 PID 复用时
/// 才读取完整映像路径。查询失败会移除旧值，避免同一个 PID 后续复用时沿用旧名称。
///
/// 线程安全：切走网络页再切回时，上一会话尚未结束的在途轮询可能与本会话并发调用
/// Resolve；内部 LruCache 不加锁，所以入口用私有锁串行化，避免缓存结构被并发改写。
/// </summary>
public sealed class PortOwnerIdentityCache
{
    private readonly LruCache<uint, ProcessIdentitySample> _entries;
    private readonly object _gate = new();

    public PortOwnerIdentityCache(int capacity = 1024)
    {
        _entries = new LruCache<uint, ProcessIdentitySample>(capacity);
    }

    public int Count
    {
        get
        {
            lock (_gate)
                return _entries.Count;
        }
    }

    public Dictionary<uint, string> Resolve(
        IReadOnlyList<PortEntry> entries,
        PortOwnerIdentity.TryGetCreateTime queryLiveCreateTime,
        PortOwnerIdentity.TryGetIdentity queryLiveIdentity,
        out int distinctOwnerCount,
        out int createTimeQueryCount,
        out int identityQueryCount,
        out int cacheHitCount)
    {
        var pids = new HashSet<uint>();
        for (int i = 0; i < entries.Count; i++)
            pids.Add(entries[i].Pid);

        distinctOwnerCount = 0;
        createTimeQueryCount = 0;
        identityQueryCount = 0;
        cacheHitCount = 0;
        var result = new Dictionary<uint, string>(pids.Count);

        lock (_gate)
        {
            foreach (uint pid in pids)
            {
                if (pid == 0 || pid == 4)
                    continue;

                distinctOwnerCount++;

                createTimeQueryCount++;
                if (!queryLiveCreateTime(pid, out long createTime))
                {
                    _entries.Remove(pid);
                    continue;
                }

                if (_entries.TryGet(pid, out ProcessIdentitySample cached)
                    && cached.CreateTime == createTime
                    && cached.Name.Length > 0)
                {
                    cacheHitCount++;
                    result[pid] = cached.Name;
                    continue;
                }

                _entries.Remove(pid);
                identityQueryCount++;
                if (queryLiveIdentity(pid, out ProcessIdentitySample identity)
                    && identity.CreateTime == createTime
                    && identity.Name.Length > 0)
                {
                    _entries.Set(pid, identity);
                    result[pid] = identity.Name;
                }
            }
        }

        return result;
    }
}
