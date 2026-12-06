using System.Windows.Threading;
using TaskMgrLite.Core;

namespace TaskMgrLite.ViewModels;

/// <summary>
/// 设置页状态机。只负责两件事：
///   1. 三个模块开关的落地（当前只影响内存状态 + 导航可见性，持久化留作后续）；
///   2. CPU 深度传感器开关与 CpuSensorViewModel 生命周期的联动，
///      以及驱动缺失/初始化失败时的横幅文案与链接。
///
/// 开关变化永远不直接触碰 LHM：真正的 Activate()/Deactivate() 发生在
/// CpuSensorViewModel 内部的后台线程上，这里只决定“要不要”，并负责兜底捕获。
/// </summary>
public sealed class SettingsViewModel : ObservableObject, IDisposable
{
    public const string PawnIoDownloadUrl = "https://pawnio.eu/";

    private readonly CpuSensorViewModel _sensor;

    private bool _performanceEnabled = true;
    private bool _portsEnabled = true;
    private bool _cpuSensorEnabled;
    private int _sensorIntervalMs = 1000;

    private bool _showDriverBanner;
    private string _bannerText = string.Empty;
    private bool _requiresElevation;
    private bool _driverMissing;

    public SettingsViewModel(Dispatcher dispatcher)
    {
        _sensor = new CpuSensorViewModel(dispatcher);
        _sensor.PropertyChanged += OnSensorPropertyChanged;

        // 读取 MSR（CPU 温度/功耗）需要管理员权限；在设置页初始化时就做一次检测，
        // 不等用户打开开关才发现——Settings 页构造即代表“用户看到了这个设置区”。
        IsElevated = ElevationHelper.IsCurrentProcessElevated();
    }

    /// <summary>当前进程是否已处于管理员提升状态。构造时判定一次；设置页生命周期内不会变化
    /// （提权只能通过整进程重启实现，重启后会是一个新的 SettingsViewModel 实例）。</summary>
    public bool IsElevated { get; }

    /// <summary>性能页/传感器页等需要同一份状态来读文字和温度；不新建第二份实例。</summary>
    public CpuSensorViewModel Sensor => _sensor;

    public bool PerformanceEnabled
    {
        get => _performanceEnabled;
        set => Set(ref _performanceEnabled, value);
    }

    public bool PortsEnabled
    {
        get => _portsEnabled;
        set => Set(ref _portsEnabled, value);
    }

    public bool CpuSensorEnabled
    {
        get => _cpuSensorEnabled;
        set
        {
            if (!Set(ref _cpuSensorEnabled, value))
                return;

            if (value)
                EnableSensor();
            else
                DisableSensor();
        }
    }

    /// <summary>当前这次打开失败是否是因为未提权（而不是驱动缺失/其它故障）。
    /// 横幅据此二选一地显示“以管理员身份重启”按钮或 PawnIO 官网链接，不会同时出现。</summary>
    public bool RequiresElevation
    {
        get => _requiresElevation;
        private set
        {
            // 自定义而不是普通 Set()：ShowElevateButton / ShowPawnIoLink 派生于这个字段，
            // 必须在它变化时一起通知，否则 XAML 绑定不会刷新，横幅会显示错误的按钮/链接组合。
            if (Set(ref _requiresElevation, value))
            {
                OnPropertyChanged(nameof(ShowElevateButton));
                OnPropertyChanged(nameof(ShowPawnIoLink));
            }
        }
    }

    /// <summary>横幅里的“以管理员身份重启”按钮可见性——等价于 <see cref="RequiresElevation"/>，
    /// 单独暴露一个语义明确的属性，避免 XAML 里对同一个布尔值做反向推断。</summary>
    public bool ShowElevateButton => ShowDriverBanner && RequiresElevation;

    /// <summary>横幅里的 PawnIO 官网链接可见性：只有确认驱动缺失时显示；未提权时还没有
    /// 调用过 Open()，不知道驱动是否存在，不该引导用户去装驱动。</summary>
    public bool ShowPawnIoLink => ShowDriverBanner && _driverMissing && !RequiresElevation;

    /// <summary>横幅"以管理员身份重启"按钮点击后触发；本类不直接拉起提权重启，
    /// 因为捕获当前 UI 状态（UiState）是 MainWindow 已有的职责，交给它处理，
    /// 保持 ElevationHelper 的调用路径只有一处（OnToastElevateClick 之外的第二处）。</summary>
    public event Action? ElevatedRestartRequested;

    public void RequestElevatedRestart() => ElevatedRestartRequested?.Invoke();

    /// <summary>采样频率下拉框绑定目标；当前只接到传感器模块的 Timer。</summary>
    public int SensorIntervalMs
    {
        get => _sensorIntervalMs;
        set
        {
            if (!Set(ref _sensorIntervalMs, value))
                return;

            // 频率变化时只有已激活才需要重启轮询；未开启时只记录意图。
            if (_cpuSensorEnabled && _sensor.IsActive)
            {
                _sensor.Deactivate();
                _sensor.Activate(_sensorIntervalMs);
            }
        }
    }

    public bool ShowDriverBanner
    {
        get => _showDriverBanner;
        private set
        {
            // 同上：ShowElevateButton / ShowPawnIoLink 同样派生于这个字段。
            if (Set(ref _showDriverBanner, value))
            {
                OnPropertyChanged(nameof(ShowElevateButton));
                OnPropertyChanged(nameof(ShowPawnIoLink));
            }
        }
    }

    public string BannerText
    {
        get => _bannerText;
        private set => Set(ref _bannerText, value);
    }

    private void EnableSensor()
    {
        ShowDriverBanner = false;
        RequiresElevation = false;
        SetDriverMissing(false);

        // 读取 MSR 需要管理员权限：未提权时直接拦截，连 LHM 的 Open() 都不调用。
        // 不提权的情况下尝试 Open() 大概率只会抛出一个含糊的访问被拒异常，
        // 不如在这里先把“为什么不可用”说清楚，并给出唯一有意义的下一步操作。
        if (!IsElevated)
        {
            RequiresElevation = true;
            ShowDriverBanner = true;
            BannerText = "读取 CPU 温度/功耗需要管理员权限。";
            Log.WriteLine("[settings] 传感器需要管理员权限，未调用 Open()");

            // 开关不能停留在“已开启”：这次没有启动任何采集，保持开启会误导用户
            // 以为温度/功耗正在读取，也会把“安装驱动/采样频率”这些后续控件暴露出来。
            // 显式传属性名：从 EnableSensor() 调用 Set 时 CallerMemberName 会是
            // "EnableSensor"，不传的话 XAML 的 CpuSensorEnabled 绑定不会刷新。
            Set(ref _cpuSensorEnabled, false, nameof(CpuSensorEnabled));
            return;
        }

        try
        {
            // Activate() 本身只起线程，几乎不可能在这里同步抛出；
            // 真正的失败（驱动缺失等）通过 Sensor 的 PropertyChanged 异步回来。
            _sensor.Activate(_sensorIntervalMs);
        }
        catch (Exception ex)
        {
            // 兜底：即便 Activate() 的同步部分出意外，也不能让开关操作崩 UI。
            Log.WriteLine("[settings] 传感器启用异常 " + ex);
            ShowDriverBanner = true;
            BannerText = "传感器初始化失败，已禁用。";
        }
    }

    private void DisableSensor()
    {
        _sensor.Deactivate();
        ShowDriverBanner = false;
        RequiresElevation = false;
        SetDriverMissing(false);
    }

    private void SetDriverMissing(bool value)
    {
        if (_driverMissing == value)
            return;

        _driverMissing = value;
        OnPropertyChanged(nameof(ShowPawnIoLink));
    }

    private void OnSensorPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(CpuSensorViewModel.DriverMissing):
                if (_sensor.DriverMissing)
                {
                    SetDriverMissing(true);
                    ShowDriverBanner = true;
                    BannerText = "未检测到 PawnIO 驱动，CPU 温度/功耗读取不可用。";
                }
                break;

            case nameof(CpuSensorViewModel.Faulted):
                if (_sensor.Faulted)
                {
                    SetDriverMissing(false);
                    ShowDriverBanner = true;
                    BannerText = "传感器初始化失败，已停用。";
                }
                break;
        }
    }

    public void Dispose()
    {
        _sensor.PropertyChanged -= OnSensorPropertyChanged;
        _sensor.Dispose();
    }
}
