namespace TaskMgrLite.Core;

/// <summary>
/// 同级排序要用的每节点取值，按节点下标与 <see cref="NodeRef"/> 对齐。
/// 只放排序会用到的四列；PID、父 PID、创建时间已经在 <see cref="NodeRef"/> 里。
/// </summary>
public readonly record struct NodeOrderValues(
    string Name,
    double CpuPercent,
    double MemoryMb,
    uint HandleCount);
