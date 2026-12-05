using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.Text;

namespace TaskMgrLite.Core;

/// <summary>
/// 权限不足时的一键提权重启。保留当前命令行参数（--real 等），
/// 并在提权前把最小 UI 状态写入临时文件，供新进程恢复。
///
/// 成功拉起提权进程后返回 true，由调用方负责退出当前实例：
/// Core 层不直接碰 Application，保持纯逻辑层不依赖 UI。
/// </summary>
public static class ElevationHelper
{
    /// <summary>
    /// 拉起提权实例。返回 true 表示新进程已启动，调用方应立即退出当前实例；
    /// 返回 false 表示用户取消或启动失败，当前实例继续运行。
    /// </summary>
    public static bool TryRestartElevated(UiState? state = null)
    {
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
            return false;

        string? statePath = null;
        if (state is UiState snapshot)
        {
            try
            {
                statePath = UiStateStore.Save(snapshot);
            }
            catch (Exception ex)
            {
                // 状态保存失败不影响提权本身；只记录原因，避免“提权后状态没恢复”无从查起
                Log.WriteLine($"[elevate] ui-state save failed pid={Environment.ProcessId} " +
                              $"type={ex.GetType().Name} msg={ex.Message}");
                statePath = null;
            }
        }

        var start = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = true,
            Verb = "runas"
        };

        string arguments = BuildArguments(Environment.GetCommandLineArgs(), statePath);
        if (arguments.Length > 0)
            start.Arguments = arguments;

        try
        {
            Process.Start(start);
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // 用户在 UAC 对话框点了“否”：这是正常选择，不写日志
            UiStateStore.TryDelete(statePath);
            return false;
        }
        catch (Exception ex)
        {
            // 只有真正的启动失败才记录；UAC 取消已经在上一个分支排除
            Log.WriteLine($"[elevate] restart failed pid={Environment.ProcessId} " +
                          $"type={ex.GetType().Name} msg={ex.Message}");
            UiStateStore.TryDelete(statePath);
            return false;
        }
    }

    /// <summary>
    /// 当前进程令牌是否已经处于管理员提升状态。调用方据此判断“提权重启”是否还有意义：
    /// 已提升后再遇到拒绝访问，通常是 PPL/系统保护，重启不会改变结果。
    /// </summary>
    public static bool IsCurrentProcessElevated()
    {
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception ex)
        {
            Log.WriteLine($"[elevate] IsCurrentProcessElevated failed " +
                          $"type={ex.GetType().Name} msg={ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 重建给新进程的参数：过滤掉旧的 --restore-ui，避免二次提权引用已删除的文件。
    /// internal 供自检直接覆盖参数拼接。
    /// </summary>
    internal static string BuildArguments(string[] args, string? restorePath)
    {
        var text = new StringBuilder(64);

        for (int i = 1; i < args.Length; i++)
        {
            if (args[i].StartsWith("--restore-ui=", StringComparison.OrdinalIgnoreCase))
                continue;

            AppendArgument(text, args[i]);
        }

        if (!string.IsNullOrEmpty(restorePath))
            AppendArgument(text, "--restore-ui=" + restorePath);

        return text.ToString();
    }

    private static void AppendArgument(StringBuilder text, string value)
    {
        if (text.Length > 0) text.Append(' ');
        AppendQuoted(text, value);
    }

    private static void AppendQuoted(StringBuilder text, string value)
    {
        if (value.Length > 0 &&
            value.IndexOfAny(new[] { ' ', '\t', '"' }) < 0)
        {
            text.Append(value);
            return;
        }

        text.Append('"');
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '"') text.Append('\\');
            text.Append(c);
        }
        text.Append('"');
    }
}
