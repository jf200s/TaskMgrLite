using TaskMgrLite.Interop;

namespace TaskMgrLite.Core;

/// <summary>
/// SeDebugProcessOpener 委托自检：非管理员不重试、非 AccessDenied 不重试、首次成功不启用、
/// 管理员 AccessDenied 只启用一次特权并重试一次、启用失败不再重试，以及原生包装器打开自身进程。
/// </summary>
public static partial class SelfTest
{
    private const int AccessDenied = 5;
    private const int InvalidParameter = 87;

    private static void DebugPrivilegeNonAdminSkipsRetry()
    {
        int opens = 0, enables = 0;
        var opener = new SeDebugProcessOpener(() => false, () => { enables++; return true; });
        IntPtr h = opener.Open((uint pid, out int error) =>
        {
            opens++;
            error = AccessDenied;
            return IntPtr.Zero;
        }, 123);

        True(h == IntPtr.Zero, "non admin returns zero handle");
        Equal(1, opens, "non admin never retries OpenProcess");
        Equal(0, enables, "non admin never calls enable SeDebug");
    }

    private static void DebugPrivilegeOtherErrorSkipsRetry()
    {
        int opens = 0, enables = 0;
        var opener = new SeDebugProcessOpener(() => true, () => { enables++; return true; });
        IntPtr h = opener.Open((uint pid, out int error) =>
        {
            opens++;
            error = InvalidParameter;
            return IntPtr.Zero;
        }, 123);

        True(h == IntPtr.Zero, "other error returns zero handle");
        Equal(1, opens, "non AccessDenied error never retries OpenProcess");
        Equal(0, enables, "non AccessDenied error never enables SeDebug");
    }

    private static void DebugPrivilegeFirstSuccessNoEnable()
    {
        int opens = 0, enables = 0;
        var expected = new IntPtr(0x1234);
        var opener = new SeDebugProcessOpener(() => true, () => { enables++; return true; });
        IntPtr h = opener.Open((uint pid, out int error) =>
        {
            opens++;
            error = 0;
            return expected;
        }, 123);

        True(h == expected, "first success handle returned unchanged");
        Equal(1, opens, "first success opens only once");
        Equal(0, enables, "first success never enables SeDebug");
    }

    private static void DebugPrivilegeAdminAccessDeniedRetriesOnce()
    {
        int opens = 0, enables = 0;
        var expected = new IntPtr(0x5678);
        var opener = new SeDebugProcessOpener(() => true, () => { enables++; return true; });

        IntPtr h = opener.Open((uint pid, out int error) =>
        {
            opens++;
            if (opens == 1) { error = AccessDenied; return IntPtr.Zero; }
            error = 0;
            return expected;
        }, 10);

        True(h == expected, "admin AccessDenied returns retry handle");
        Equal(2, opens, "admin AccessDenied opens exactly twice");
        Equal(1, enables, "enable called once");

        // 第二次仍 AccessDenied 时也不能第三次重试。
        IntPtr failH = opener.Open((uint pid, out int error) =>
        {
            opens++;
            error = AccessDenied;
            return IntPtr.Zero;
        }, 11);
        True(failH == IntPtr.Zero, "retry failure returns zero");
        Equal(4, opens, "retry failure stops after one retry (2 + 2)");
    }

    private static void DebugPrivilegeEnableFailureNoRetry()
    {
        int opens = 0, enables = 0;
        var opener = new SeDebugProcessOpener(() => true, () => { enables++; return false; });

        for (int i = 0; i < 2; i++)
        {
            IntPtr h = opener.Open((uint pid, out int error) =>
            {
                opens++;
                error = AccessDenied;
                return IntPtr.Zero;
            }, 50 + (uint)i);
            True(h == IntPtr.Zero, "enable failure returns zero without retry");
        }

        Equal(2, opens, "enable failure never calls OpenProcess again");
        Equal(1, enables, "failed privilege enable is attempted only once per process");
    }

    private static void DebugPrivilegeEnabledOnceAcrossProcesses()
    {
        int opens = 0, enables = 0;
        var expected = new IntPtr(0x9999);
        var opener = new SeDebugProcessOpener(() => true, () => { enables++; return true; });

        for (uint pid = 1; pid <= 2; pid++)
        {
            IntPtr h = opener.Open((uint p, out int error) =>
            {
                opens++;
                if (opens % 2 == 1) { error = AccessDenied; return IntPtr.Zero; }
                error = 0;
                return expected;
            }, pid);
            True(h == expected, "second process also gets retry handle");
        }

        Equal(4, opens, "each of two processes opened twice");
        Equal(1, enables, "SeDebugPrivilege enabled at most once per opener lifetime");
    }

    private static void DebugPrivilegeNativeOpenOwnProcess()
    {
        uint self = (uint)Environment.ProcessId;
        var opener = new SeDebugProcessOpener();
        IntPtr handle = opener.OpenLimitedWithFallback(self);
        True(handle != IntPtr.Zero, "native opener opens own process handle");
        if (handle != IntPtr.Zero)
            NativeMethods.CloseHandle(handle);
    }
}
