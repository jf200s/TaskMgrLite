using System.Diagnostics;
using TaskMgrLite.Interop;

namespace TaskMgrLite.Core;

/// <summary>读取某个进程当前可执行文件路径与创建时间；句柄/权限失败返回 false。</summary>
internal delegate bool TryGetProcessPath(ProcKey key, out long createTime, out string? path);

/// <summary>
/// 文件描述的纯缓存逻辑：按 exe 路径做有界 LRU 去重（同路径多进程只读一次版本资源），
/// null 结果也缓存（路径拒绝访问 / 无版本描述 / 读取异常），避免每帧重试失败项。
/// 非线程安全：调用方把它限定在单一后台 worker 线程使用（与 <see cref="LruCache{TKey, TValue}"/> 约定一致）。
/// </summary>
internal sealed class FileDescriptionCache
{
    private readonly LruCache<string, string?> _byPath;

    public FileDescriptionCache(int pathCapacity)
    {
        _byPath = new LruCache<string, string?>(pathCapacity);
    }

    internal int CachedPathCount => _byPath.Count;

    /// <summary>
    /// 先核对外部读到的创建时间与 key 是否一致（防 PID 复用串名），再按路径缓存查/读文件描述。
    /// 描述为空或全空白统一归一成 null，由 ProcessFilter 回退到映像名匹配。
    /// </summary>
    public string? Resolve(
        ProcKey key,
        TryGetProcessPath tryGetPath,
        Func<string, string?> readDescription)
    {
        if (!tryGetPath(key, out long createTime, out string? path) || string.IsNullOrWhiteSpace(path))
            return null;

        if (key.CreateTime != 0 && createTime != key.CreateTime)
            return null;

        if (_byPath.TryGet(path, out string? cached))
            return cached;

        string? description = null;
        try
        {
            string? raw = readDescription(path);
            if (!string.IsNullOrWhiteSpace(raw))
                description = raw;
        }
        catch
        {
            // 文件已被删除或版本资源损坏：按无描述负缓存，不重试刷异常。
        }

        _byPath.Set(path, description);
        return description;
    }
}

/// <summary>
/// 文件描述的系统读取器：OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION) 读路径并核对创建时间，
/// AccessDenied 时仅由 SeDebugProcessOpener 在管理员令牌下尝试一次 SeDebug 重试（不影响其他流程）。
/// 版本描述用 .NET 自带 FileVersionInfo 读取，不引第三方包。只在后台 worker 线程调用。
/// </summary>
internal static class FileDescriptionReader
{
    public static bool TryGetPath(ProcKey key, out long createTime, out string? path)
    {
        createTime = 0;
        path = null;
        if (key.Pid == 0) return false;

        IntPtr handle = SeDebugProcessOpener.Shared.OpenLimitedWithFallback(key.Pid);
        if (handle == IntPtr.Zero) return false;

        try
        {
            if (!NativeMethods.GetProcessTimes(
                    handle, out NativeMethods.FileTime creation, out _, out _, out _))
                return false;

            createTime = creation.ToLong();
            if (ProcessDetailsReader.ReadImagePath(handle, out path) != ProcessInfoStatus.Ok)
            {
                path = null;
                return false;
            }

            return true;
        }
        finally
        {
            NativeMethods.CloseHandle(handle);
        }
    }

    public static string? ReadVersionDescription(string path) =>
        FileVersionInfo.GetVersionInfo(path).FileDescription;
}
