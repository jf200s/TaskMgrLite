using System.Windows.Threading;
using TaskMgrLite.Core;
using TaskMgrLite.Sensors;

namespace TaskMgrLite.ViewModels;

/// <summary>
/// CPU 深度传感器（温度/功耗）的 UI 层包装。
///
/// 只做编组：LhmSensorService 的事件在后台线程触发，这里用 Dispatcher 搬回 UI 线程
/// 再更新可绑定属性；本类本身不执行任何 LHM 调用，UI 线程永远不碰 LHM。
///
/// Activate()/Deactivate() 是幂等的外观方法，供设置开关和性能页的可见性状态机调用。
/// </summary>
public sealed class CpuSensorViewModel : ObservableObject, IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly LhmSensorService _service = new();
    private bool _disposed;

    private bool _isActive;
    private bool _driverMissing;
    private bool _faulted;
    private string? _temperatureText;
    private string? _powerText;

    public CpuSensorViewModel(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _service.StateChanged += OnServiceStateChanged;
        _service.SnapshotReady += OnSnapshotReady;
    }

    /// <summary>性能页 CPU 卡片用：有效时形如 "🌡️ 62°C"，否则为 null（View 直接隐藏，不显示错误码）。</summary>
    public string? TemperatureText
    {
        get => _temperatureText;
        private set => Set(ref _temperatureText, value);
    }

    /// <summary>同上，形如 "⚡ 18W"。</summary>
    public string? PowerText
    {
        get => _powerText;
        private set => Set(ref _powerText, value);
    }

    public bool IsActive
    {
        get => _isActive;
        private set => Set(ref _isActive, value);
    }

    /// <summary>设置页/传感器页横幅：驱动未安装。</summary>
    public bool DriverMissing
    {
        get => _driverMissing;
        private set => Set(ref _driverMissing, value);
    }

    /// <summary>其它初始化失败（非驱动缺失）。横幅文案不同，但处理方式一致：隐藏数据，不崩溃。</summary>
    public bool Faulted
    {
        get => _faulted;
        private set => Set(ref _faulted, value);
    }

    /// <summary>
    /// 启动后台初始化 + 轮询。调用方（设置开关 / 性能页可见性）保证不会在已经
    /// Active 时重复调用；服务内部也做了幂等保护，双重兜底。
    /// </summary>
    public void Activate(int intervalMs = 1000)
    {
        if (_disposed) return;

        IsActive = true;
        DriverMissing = false;
        Faulted = false;
        TemperatureText = null;
        PowerText = null;

        _service.Activate(intervalMs);
        Log.WriteLine("[sensor] activate requested");
    }

    /// <summary>安全停止轮询线程并释放驱动句柄。</summary>
    public void Deactivate()
    {
        if (!IsActive) return;

        _service.Deactivate();
        IsActive = false;
        TemperatureText = null;
        PowerText = null;
        Log.WriteLine("[sensor] deactivated");
    }

    private void OnServiceStateChanged(SensorState state)
    {
        RunOnUiThread(() =>
        {
            switch (state)
            {
                case SensorState.DriverMissing:
                    DriverMissing = true;
                    Faulted = false;
                    TemperatureText = null;
                    PowerText = null;
                    Log.WriteLine("[sensor] driver missing");
                    break;

                case SensorState.Faulted:
                    DriverMissing = false;
                    Faulted = true;
                    TemperatureText = null;
                    PowerText = null;
                    Log.WriteLine("[sensor] faulted");
                    break;

                case SensorState.Running:
                    DriverMissing = false;
                    Faulted = false;
                    break;

                case SensorState.Idle:
                    IsActive = false;
                    break;
            }
        });
    }

    private void OnSnapshotReady(CpuSensorSnapshot snapshot)
    {
        RunOnUiThread(() =>
        {
            // 事件可能在 Deactivate() 之后才被 Dispatcher 派发；关闭后的旧快照
            // 不能再把已经清空的温度/功耗文字填回去。
            if (!IsActive)
                return;

            if (!snapshot.Valid)
            {
                // 读取失败/不支持：直接隐藏文字，不显示错误码（卡片要求）。
                TemperatureText = null;
                PowerText = null;
                return;
            }

            TemperatureText = snapshot.TemperatureC is double t ? $"🌡️ {t:0}°C" : null;
            PowerText = snapshot.PackagePowerW is double p ? $"⚡ {p:0}W" : null;
        });
    }

    private void RunOnUiThread(Action action)
    {
        if (_dispatcher.CheckAccess())
            action();
        else
            _dispatcher.BeginInvoke(DispatcherPriority.DataBind, action);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _service.StateChanged -= OnServiceStateChanged;
        _service.SnapshotReady -= OnSnapshotReady;
        _service.Dispose();
    }
}
