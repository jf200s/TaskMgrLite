using System.Runtime.InteropServices;
using TaskMgrLite.Interop;

namespace TaskMgrLite.Core;

/// <summary>以受限查询权限打开进程句柄；失败时通过 error 返回 GetLastWin32Error。</summary>
internal delegate IntPtr OpenLimitedProcess(uint pid, out int error);

/// <summary>
/// 仅在「当前进程持有已提升的管理员令牌」且首次 OpenProcess 返回 AccessDenied 时，
/// 为进程开启一次 SeDebugPrivilege（成功或失败都只尝试一次）并重试一次 OpenProcess。
/// 非管理员令牌或非 AccessDenied 失败绝不触碰令牌、不重试。仅用于文件描述路径读取，不改杀进程等其他流程。
/// </summary>
internal sealed class SeDebugProcessOpener
{
    private readonly Func<bool> _isAdminToken;
    private readonly Func<bool> _enableDebugPrivilege;
    private readonly object _sync = new();
    private bool _debugEnableAttempted;
    private bool _debugEnabled;

    public SeDebugProcessOpener()
        : this(IsCurrentTokenElevated, TryEnableSeDebugPrivilege)
    {
    }

    internal SeDebugProcessOpener(Func<bool> isAdminToken, Func<bool> enableDebugPrivilege)
    {
        _isAdminToken = isAdminToken;
        _enableDebugPrivilege = enableDebugPrivilege;
    }

    public static SeDebugProcessOpener Shared { get; } = new();

    public IntPtr OpenLimitedWithFallback(uint pid) => Open(NativeOpenLimited, pid);

    public IntPtr Open(OpenLimitedProcess openProcess, uint pid)
    {
        IntPtr handle = openProcess(pid, out int error);
        if (handle != IntPtr.Zero || error != NativeMethods.ERROR_ACCESS_DENIED)
            return handle;

        if (!_isAdminToken())
            return IntPtr.Zero;

        lock (_sync)
        {
            if (!_debugEnableAttempted)
            {
                _debugEnableAttempted = true;
                _debugEnabled = _enableDebugPrivilege();
            }

            if (!_debugEnabled)
                return IntPtr.Zero;

            return openProcess(pid, out _);
        }
    }

    private static IntPtr NativeOpenLimited(uint pid, out int error)
    {
        IntPtr handle = NativeMethods.OpenProcess(
            NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        error = handle == IntPtr.Zero ? Marshal.GetLastWin32Error() : NativeMethods.ERROR_SUCCESS;
        return handle;
    }

    private static bool IsCurrentTokenElevated()
    {
        if (!NativeMethods.OpenProcessToken(
                NativeMethods.GetCurrentProcess(), NativeMethods.TOKEN_QUERY, out IntPtr token))
            return false;

        try
        {
            unsafe
            {
                uint elevated = 0;
                return NativeMethods.GetTokenInformation(
                           token, NativeMethods.TokenElevation, (IntPtr)(&elevated), sizeof(uint), out int written)
                       && written == sizeof(uint)
                       && elevated != 0;
            }
        }
        finally
        {
            NativeMethods.CloseHandle(token);
        }
    }

    private static bool TryEnableSeDebugPrivilege()
    {
        if (!NativeMethods.OpenProcessToken(
                NativeMethods.GetCurrentProcess(),
                NativeMethods.TOKEN_ADJUST_PRIVILEGES | NativeMethods.TOKEN_QUERY,
                out IntPtr token))
            return false;

        try
        {
            if (!NativeMethods.LookupPrivilegeValueW(null, "SeDebugPrivilege", out NativeMethods.LUID luid))
                return false;

            var privileges = new NativeMethods.TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = NativeMethods.SE_PRIVILEGE_ENABLED
            };
            if (!NativeMethods.AdjustTokenPrivileges(token, false, ref privileges, 0, IntPtr.Zero, IntPtr.Zero))
                return false;

            // AdjustTokenPrivileges 部分未授予时也会返回 true，必须再查 GetLastError == ERROR_SUCCESS。
            return Marshal.GetLastWin32Error() == NativeMethods.ERROR_SUCCESS;
        }
        finally
        {
            NativeMethods.CloseHandle(token);
        }
    }
}
