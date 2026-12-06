namespace TaskMgrLite.Sensors;

/// <summary>CPU 深度传感器模块的生命周期状态。全部在后台线程产生，经由事件编组给订阅方处理的线程。</summary>
public enum SensorState
{
    /// <summary>未启动 / 已停止。</summary>
    Idle,

    /// <summary>后台线程已启动，正在 Open() 枚举硬件（可能有数秒 CPU 峰值）。</summary>
    Initializing,

    /// <summary>枚举成功，正在按设置的频率轮询。</summary>
    Running,

    /// <summary>Open() 失败，且失败原因判定为 PawnIO 驱动未安装/未签名/被拒绝加载。</summary>
    DriverMissing,

    /// <summary>Open() 或轮询过程中出现其它未分类异常；模块已自行停用。</summary>
    Faulted
}

/// <summary>单次轮询结果。值类型，后台线程产生、UI 线程消费，不跨线程共享引用。</summary>
public readonly struct CpuSensorSnapshot
{
    public bool Valid { get; init; }
    public double? TemperatureC { get; init; }
    public double? PackagePowerW { get; init; }

    public static readonly CpuSensorSnapshot Empty = new() { Valid = false };
}
