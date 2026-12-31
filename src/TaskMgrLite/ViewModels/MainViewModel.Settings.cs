using TaskMgrLite.Core;

namespace TaskMgrLite.ViewModels;

public sealed partial class MainViewModel
{
    private AppSettings _settings;
    private string? _settingsPath;

    /// <summary>当前生效的轮询设置。</summary>
    public AppSettings Settings => _settings;

    private void InitializeSettings(AppSettings? settings, string? settingsPath)
    {
        _settingsPath = settingsPath;
        _settings = (settings ?? AppSettings.Default).Normalize();
    }

    private string BuildModeText() => UseRealData
        ? $"真实数据 · {PollingRate.FormatHz(_settings.ProcessIntervalMs)} 采集线程"
        : $"假数据 · {FakeProcessData.Total} 行（--fake）";

    /// <summary>
    /// 应用设置：内存立即生效并直接下发到三条管线（进程采集器、端口轮询、性能页），
    /// 同时尽力持久化到设置文件；保存失败只记日志，不影响当前会话使用新值。
    /// 返回值表示是否成功写入设置文件。
    /// </summary>
    public bool ApplySettings(AppSettings settings)
    {
        AppSettings normalized = settings.Normalize();
        bool changed = normalized != _settings;
        _settings = normalized;
        bool saved = AppSettingsStore.TrySave(_settings, _settingsPath);

        if (!changed)
            return saved;

        _collector?.SetInterval(_settings.ProcessIntervalMs);
        _network?.SetInterval(_settings.NetworkIntervalMs);
        _performance?.SetInterval(_settings.PerformanceIntervalMs);
        _modeText = BuildModeText();

        OnPropertyChanged(nameof(Settings));
        OnPropertyChanged(nameof(ModeText));
        return saved;
    }
}
