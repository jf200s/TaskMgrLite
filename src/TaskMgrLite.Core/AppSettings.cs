using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace TaskMgrLite.Core;

/// <summary>
/// 三条轮询管线的自定义间隔（毫秒）。未显式保存时使用默认值：
/// 进程 1000ms、网络端口 500ms、性能 1000ms。所有值都限制在 [MinIntervalMs, MaxIntervalMs]。
/// </summary>
public readonly record struct AppSettings(
    int ProcessIntervalMs = AppSettings.DefaultProcessIntervalMs,
    int NetworkIntervalMs = AppSettings.DefaultNetworkIntervalMs,
    int PerformanceIntervalMs = AppSettings.DefaultPerformanceIntervalMs)
{
    public const int MinIntervalMs = 200;
    public const int MaxIntervalMs = 10_000;
    public const int DefaultProcessIntervalMs = 1000;
    public const int DefaultNetworkIntervalMs = 500;
    public const int DefaultPerformanceIntervalMs = 1000;

    public static AppSettings Default => new(
        DefaultProcessIntervalMs,
        DefaultNetworkIntervalMs,
        DefaultPerformanceIntervalMs);

    /// <summary>运行时归一：0/负数回落默认值，越界夹到边界；用于构造器和 SetInterval。</summary>
    public static int NormalizeInterval(int value, int fallback)
    {
        int safeFallback = Math.Clamp(fallback, MinIntervalMs, MaxIntervalMs);
        if (value <= 0) return safeFallback;
        if (value < MinIntervalMs) return MinIntervalMs;
        if (value > MaxIntervalMs) return MaxIntervalMs;
        return value;
    }

    /// <summary>把越界或缺失（0/负数）的字段各自归一：缺失回落默认值，越界夹到边界。</summary>
    public AppSettings Normalize() => new(
        NormalizeInterval(ProcessIntervalMs, DefaultProcessIntervalMs),
        NormalizeInterval(NetworkIntervalMs, DefaultNetworkIntervalMs),
        NormalizeInterval(PerformanceIntervalMs, DefaultPerformanceIntervalMs));

    /// <summary>UI 输入校验：三个值都必须是范围内的整数。与 Normalize 的容错语义区分开。</summary>
    public static bool TryCreate(
        int processMs,
        int networkMs,
        int performanceMs,
        out AppSettings settings,
        out string? error)
    {
        settings = default;
        error = null;

        if (!InRange(processMs))
        {
            error = $"进程采集间隔必须在 {MinIntervalMs}–{MaxIntervalMs} ms 之间。";
            return false;
        }

        if (!InRange(networkMs))
        {
            error = $"网络端口轮询间隔必须在 {MinIntervalMs}–{MaxIntervalMs} ms 之间。";
            return false;
        }

        if (!InRange(performanceMs))
        {
            error = $"性能采集间隔必须在 {MinIntervalMs}–{MaxIntervalMs} ms 之间。";
            return false;
        }

        settings = new AppSettings(processMs, networkMs, performanceMs);
        return true;
    }

    /// <summary>从设置对话框文本解析：三个输入都必须是范围内的整数毫秒。</summary>
    public static bool TryParse(
        string? processText,
        string? networkText,
        string? performanceText,
        out AppSettings settings,
        out string? error)
    {
        settings = default;
        error = null;

        if (!TryParseOne(processText, "进程采集间隔", out int processMs, out error) ||
            !TryParseOne(networkText, "网络端口轮询间隔", out int networkMs, out error) ||
            !TryParseOne(performanceText, "性能采集间隔", out int performanceMs, out error))
        {
            return false;
        }

        return TryCreate(processMs, networkMs, performanceMs, out settings, out error);
    }

    private static bool TryParseOne(string? text, string label, out int value, out string? error)
    {
        error = null;
        if (!int.TryParse((text ?? string.Empty).Trim(), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out value) || !InRange(value))
        {
            value = 0;
            error = $"{label}必须是 {MinIntervalMs}–{MaxIntervalMs} 之间的整数毫秒。";
            return false;
        }

        return true;
    }

    private static bool InRange(int value) => value >= MinIntervalMs && value <= MaxIntervalMs;
}

/// <summary>轮询频率与窗口的界面文案格式化：默认值保持与旧文案一致（2Hz、1s、60 秒）。</summary>
public static class PollingRate
{
    public static string FormatHz(int intervalMs)
    {
        double hz = 1000.0 / Math.Max(1, intervalMs);
        return hz.ToString("0.##", CultureInfo.InvariantCulture) + "Hz";
    }

    public static string FormatSeconds(int intervalMs)
    {
        double seconds = Math.Max(1, intervalMs) / 1000.0;
        return seconds.ToString("0.###", CultureInfo.InvariantCulture) + "s";
    }

    public static string FormatDuration(int totalMs)
    {
        double seconds = Math.Max(0, totalMs) / 1000.0;
        return seconds.ToString("0.###", CultureInfo.InvariantCulture) + " 秒";
    }
}

/// <summary>
/// 用户设置的持久化：%LOCALAPPDATA%\TaskMgrLite\settings.json。
/// 读取失败、版本不符或损坏时回落默认值并记日志；保存失败返回 false，不抛异常中断主流程。
/// </summary>
public static class AppSettingsStore
{
    public const int Version = 1;
    public const int MaxBytes = 16 * 1024;

    private sealed class SettingsDto
    {
        public int Version { get; set; }
        public int ProcessIntervalMs { get; set; }
        public int NetworkIntervalMs { get; set; }
        public int PerformanceIntervalMs { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public static string DefaultPath
    {
        get
        {
            string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(baseDir))
                baseDir = Path.GetTempPath();

            return Path.Combine(baseDir, "TaskMgrLite", "settings.json");
        }
    }

    public static AppSettings Load(string? path = null)
    {
        string file = ResolvePath(path);

        try
        {
            var info = new FileInfo(file);
            if (!info.Exists)
                return AppSettings.Default;

            if (info.Length > MaxBytes)
            {
                Log.WriteLine($"[settings] 文件过大已忽略 path={file} bytes={info.Length}");
                return AppSettings.Default;
            }

            string json = File.ReadAllText(file, Encoding.UTF8);
            SettingsDto? dto = JsonSerializer.Deserialize<SettingsDto>(json, JsonOptions);
            if (dto is null || dto.Version != Version)
            {
                Log.WriteLine($"[settings] 版本或内容无效已忽略 path={file} version={dto?.Version}");
                return AppSettings.Default;
            }

            return new AppSettings(
                dto.ProcessIntervalMs,
                dto.NetworkIntervalMs,
                dto.PerformanceIntervalMs).Normalize();
        }
        catch (Exception ex)
        {
            Log.WriteLine($"[settings] 读取失败已回落默认值 path={file} {ex.GetType().Name}: {ex.Message}");
            return AppSettings.Default;
        }
    }

    public static bool TrySave(AppSettings settings, string? path = null)
    {
        string file = ResolvePath(path);
        AppSettings normalized = settings.Normalize();
        var dto = new SettingsDto
        {
            Version = Version,
            ProcessIntervalMs = normalized.ProcessIntervalMs,
            NetworkIntervalMs = normalized.NetworkIntervalMs,
            PerformanceIntervalMs = normalized.PerformanceIntervalMs
        };

        string tmp = file + ".tmp";
        try
        {
            string? dir = Path.GetDirectoryName(file);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            File.WriteAllText(
                tmp,
                JsonSerializer.Serialize(dto, JsonOptions),
                new UTF8Encoding(false));
            File.Move(tmp, file, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            Log.WriteLine($"[settings] 保存失败 path={file} {ex.GetType().Name}: {ex.Message}");
            try
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }
            catch
            {
                // 临时文件清理失败不影响主流程。
            }

            return false;
        }
    }

    private static string ResolvePath(string? path) =>
        string.IsNullOrWhiteSpace(path) ? DefaultPath : Path.GetFullPath(path);
}
