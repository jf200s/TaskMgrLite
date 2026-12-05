namespace TaskMgrLite.Core;

/// <summary>
/// 进程的稳定 identity。PID 会被复用，必须带创建时间。
/// </summary>
public readonly record struct ProcKey(uint Pid, long CreateTime);
