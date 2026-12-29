using TaskMgrLite.Interop;

namespace TaskMgrLite.Core;

/// <summary>
/// 查询某个 PID 现在（调用时刻）的创建时间，用于核验缓存身份是否仍然有效。
///
/// 和 <see cref="ProcessTerminator.Kill"/> 校验 PID 复用用的是同一对 API
/// （OpenProcess + GetProcessTimes），但这里只做一次性只读查询，独立管理
/// 自己的句柄——不与 Kill 的“等待 + 结束”共享同一个 handle 生命周期，
/// 调用方各自 OpenProcess/CloseHandle，互不影响。
/// </summary>
public static class ProcessIdentity
{
    private const uint QueryAccess = NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION;

    /// <summary>
    /// Idle(0) / System(4) 直接拒绝，和 ProcessTerminator 的系统进程规则一致——
    /// 这两个 PID 没有真正的创建时间可比较。
    /// </summary>
    public static bool TryGetLiveCreateTime(uint pid, out long createTime)
    {
        createTime = 0;

        if (pid == 0 || pid == 4)
            return false;

        IntPtr handle = NativeMethods.OpenProcess(QueryAccess, false, pid);
        if (handle == IntPtr.Zero)
            return false;

        try
        {
            if (!NativeMethods.GetProcessTimes(
                    handle, out NativeMethods.FileTime creation, out _, out _, out _))
                return false;

            createTime = creation.ToLong();
            return true;
        }
        finally
        {
            NativeMethods.CloseHandle(handle);
        }
    }

    /// <summary>
    /// 读取当前进程的创建时间和映像名。调用方传入的是端口帧里的 PID，
    /// 因此身份来源与端口帧处于同一个轮询周期，不依赖上一份 1Hz 进程快照。
    /// </summary>
    public static bool TryGetLiveIdentity(uint pid, out ProcessIdentitySample identity)
    {
        identity = default;

        if (pid == 0 || pid == 4)
            return false;

        IntPtr handle = NativeMethods.OpenProcess(QueryAccess, false, pid);
        if (handle == IntPtr.Zero)
            return false;

        try
        {
            if (!NativeMethods.GetProcessTimes(
                    handle, out NativeMethods.FileTime creation, out _, out _, out _))
            {
                return false;
            }

            if (ProcessDetailsReader.ReadImagePath(handle, out string? path) != ProcessInfoStatus.Ok
                || string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            int separator = path.LastIndexOfAny(['\\', '/']);
            string name = separator >= 0 ? path[(separator + 1)..] : path;
            identity = new ProcessIdentitySample(creation.ToLong(), name);
            return name.Length > 0;
        }
        finally
        {
            NativeMethods.CloseHandle(handle);
        }
    }
}
