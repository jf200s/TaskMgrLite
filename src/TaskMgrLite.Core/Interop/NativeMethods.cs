using System.Runtime.InteropServices;
using System.Text;

namespace TaskMgrLite.Interop;

/// <summary>
/// 进程、令牌等通用 P/Invoke。工程里的原生声明按来源分文件放在 Interop/：
///   - NativeMethods.cs：ntdll / kernel32 / advapi32 的进程与句柄相关声明；
///   - MetricsNative.cs：性能计数器、内存、网卡结构体与 iphlpapi 声明；
///   - DxCoreNative.cs：DXCore COM 接口（vtable 布局必须原样保留）；
///   - PortNative.cs：TCP / UDP 端口表查询。
/// 按来源分文件而不是全塞一处，是因为各块的布局审计和句柄生命周期互不相干。
/// </summary>
internal static class NativeMethods
{
    public const int SystemProcessInformation = 5;
    public const int ProcessCommandLineInformation = 60;

    public const uint STATUS_SUCCESS = 0x0000_0000u;
    public const uint STATUS_INFO_LENGTH_MISMATCH = 0xC000_0004u;
    public const uint STATUS_BUFFER_TOO_SMALL = 0xC000_0023u;
    public const uint STATUS_BUFFER_OVERFLOW = 0x8000_0005u;
    public const uint STATUS_ACCESS_DENIED = 0xC000_0022u;
    public const uint STATUS_INVALID_PARAMETER = 0xC000_000Du;

    public const uint PROCESS_TERMINATE = 0x0001;
    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    public const uint SYNCHRONIZE = 0x0010_0000;
    public const uint TOKEN_QUERY = 0x0008;
    public const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
    public const uint SE_PRIVILEGE_ENABLED = 0x0000_0002;

    public const int TokenUser = 1;
    public const int TokenElevation = 20;

    public const int ERROR_SUCCESS = 0;

    public const uint WAIT_OBJECT_0 = 0x0000_0000u;

    public const int ERROR_ACCESS_DENIED = 5;
    public const int ERROR_INVALID_HANDLE = 6;
    public const int ERROR_INVALID_PARAMETER = 87;
    public const int ERROR_INSUFFICIENT_BUFFER = 122;
    public const int ERROR_NOT_FOUND = 1168;

    [DllImport("ntdll.dll")]
    public static extern uint NtQuerySystemInformation(
        int systemInformationClass,
        IntPtr systemInformation,
        int systemInformationLength,
        out int returnLength);

    [DllImport("ntdll.dll")]
    public static extern uint NtQueryInformationProcess(
        IntPtr processHandle,
        int processInformationClass,
        IntPtr processInformation,
        int processInformationLength,
        out int returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr OpenProcess(
        uint desiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetProcessTimes(
        IntPtr processHandle,
        out FileTime creationTime,
        out FileTime exitTime,
        out FileTime kernelTime,
        out FileTime userTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool QueryFullProcessImageNameW(
        IntPtr processHandle,
        uint flags,
        [Out] StringBuilder exeName,
        ref int size);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool OpenProcessToken(
        IntPtr processHandle,
        uint desiredAccess,
        out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetTokenInformation(
        IntPtr tokenHandle,
        int tokenInformationClass,
        IntPtr tokenInformation,
        int tokenInformationLength,
        out int returnLength);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool LookupPrivilegeValueW(
        string? systemName,
        string name,
        out LUID luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AdjustTokenPrivileges(
        IntPtr tokenHandle,
        [MarshalAs(UnmanagedType.Bool)] bool disableAllPrivileges,
        ref TOKEN_PRIVILEGES newState,
        int bufferLength,
        IntPtr previousState,
        IntPtr returnLength);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool LookupAccountSidW(
        string? systemName,
        IntPtr sid,
        StringBuilder name,
        ref int nameLength,
        StringBuilder domain,
        ref int domainLength,
        out int sidNameUse);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool TerminateProcess(IntPtr processHandle, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll")]
    public static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetProcessHandleCount(IntPtr process, out uint handleCount);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AttachConsole(int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AllocConsole();

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetProcessMemoryInfo(
        IntPtr process,
        ref PROCESS_MEMORY_COUNTERS_EX counters,
        int size);

    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(
        IntPtr hwnd,
        int attribute,
        ref int value,
        int size);

    [DllImport("dwmapi.dll")]
    public static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

    public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    public const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

    public const int DWMWCP_ROUND = 2;
    public const int DWMSBT_MAINWINDOW = 2;

    // 未文档化的 WCA_REDIRECTIONBITMAP_FILL_COLOR（0x23）：DWM 在窗口画出首帧前
    // 用它填充尚未绘制的重定向表面，默认是白色。Windows 11 24H2 起才接受，旧系统返回 false。
    public const int WCA_REDIRECTIONBITMAP_FILL_COLOR = 0x23;

    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWCOMPOSITIONATTRIBDATA
    {
        public int Attrib;
        public IntPtr pvData;
        public int cbData;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowCompositionAttribute(
        IntPtr hwnd,
        ref WINDOWCOMPOSITIONATTRIBDATA data);

    /// <summary>
    /// COLORREF 是 0x00BBGGRR；存放值的高字节必须是 0xFF，传 0 会重置属性而不是黑色。
    /// </summary>
    public static int RedirectionFillColor(byte r, byte g, byte b) =>
        unchecked((int)(0xFF000000u | ((uint)b << 16) | ((uint)g << 8) | r));

    public static bool TrySetRedirectionFillColor(IntPtr hwnd, int fillColor)
    {
        unsafe
        {
            int value = fillColor;
            var data = new WINDOWCOMPOSITIONATTRIBDATA
            {
                Attrib = WCA_REDIRECTIONBITMAP_FILL_COLOR,
                pvData = (IntPtr)(&value),
                cbData = sizeof(int)
            };
            return SetWindowCompositionAttribute(hwnd, ref data);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MARGINS
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    // 单特权时与原生 TOKEN_PRIVILEGES（含 1 个 LUID_AND_ATTRIBUTES）字节布局一致。
    [StructLayout(LayoutKind.Sequential)]
    public struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID Luid;
        public uint Attributes;
    }

    /// <summary>FILETIME 是两个 DWORD；CreateTime 与快照里的 100ns 计数直接可比。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct FileTime
    {
        public uint Low;
        public uint High;

        public readonly long ToLong() => ((long)High << 32) | Low;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PROCESS_MEMORY_COUNTERS_EX
    {
        public uint cb;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
        public nuint PrivateUsage;
    }
}
