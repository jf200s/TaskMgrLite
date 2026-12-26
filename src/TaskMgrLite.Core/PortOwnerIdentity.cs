namespace TaskMgrLite.Core;

/// <summary>
/// 已知进程的创建时间 + 显示名，用于核验端口 owner PID 的身份。
/// </summary>
public readonly record struct ProcessIdentitySample(long CreateTime, string Name);

/// <summary>
/// 把一帧端口快照里的 owner PID 解析成“可信名字”：只有当前进程的
/// 创建时间与进程快照里缓存的创建时间一致时才采用该名字；查询失败
/// （进程已退出）或创建时间不一致（PID 已被复用）都不返回名字，
/// 调用方原有的 Unknown/System 兜底会自然接管。
///
/// 纯函数：OS 查询通过委托注入，--selftest 不需要真实进程即可覆盖
/// 全部分支，与 CommandLineReader.GrowBuffer 的测试口子是同一种写法。
/// </summary>
public static class PortOwnerIdentity
{
    public delegate bool TryGetCreateTime(uint pid, out long createTime);

    /// <summary>从进程快照提取 PID → (创建时间, 显示名) 身份表，供端口后台线程核验 PID 复用。</summary>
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
}
