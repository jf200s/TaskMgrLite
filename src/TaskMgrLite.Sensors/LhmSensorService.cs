using System.Diagnostics;
using System.IO;
using System.Threading;
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.PawnIo;

namespace TaskMgrLite.Sensors;

/// <summary>
/// LibreHardwareMonitorLib 的最小化封装：只读 CPU 温度 / 包功耗。
///
/// 生命周期与分配隔离（对应主程序“核心采集零分配”的底线）：
///   - Activate() 只创建并启动一个 BelowNormal 后台线程，立即返回，不在调用线程做任何 LHM 调用；
///   - 线程内部才 new Computer() 并 Open()——这一步可能枚举硬件造成数秒 CPU 峰值，
///     且 Open() 需要 PawnIO 驱动（0.9.6 起）；驱动缺失时在这里被捕获，不向上抛出到 UI 线程；
///   - 之后按 _intervalMs 轮询 Update()，结果通过 SnapshotReady 发布（后台线程触发）；
///   - Deactivate() 置位停止信号、Join 线程，确认线程退出后才调用 Close() 释放驱动句柄，
///     避免 Close() 和轮询线程里的 Update() 发生竞争。
///
/// generation token：Activate()/Deactivate() 都会递增 _generation。线程在 Open() 返回、
/// 即将发布 _computer/状态之前会先核对自己启动时拿到的 generation 是否仍是当前值——
/// 如果 Deactivate() 已经因为 Join 超时放弃并把状态设成 Idle，这个检查能让"迟到"的 Open()
/// 结果自行 Close() 并丢弃，不会把 Idle 覆盖回 Running、留下一个没有工作线程在维护的
/// "幽灵" Computer 实例（此前必须重启整个程序才能恢复，现在重新开关一次即可）。
/// 轮询循环和快照发布走同一道 generation 校验：Deactivate 超时后即使旧线程还卡在
/// Update() 里，返回后也会停止循环，且不会把上一代的数据发布到新一代/已关闭的 UI。
///
/// 所有 LHM 调用都发生在这根后台线程上，不进入主采集路径（进程/网络/端口）的
/// 稳态 0B 分配统计；--stats 目前不单列传感器分配。
/// </summary>
public sealed class LhmSensorService : IDisposable
{
    private readonly object _gate = new();
    private readonly ManualResetEventSlim _stop = new(initialState: false);

    // 物理合理范围：驱动缺失时 LHM 可能读回全 0 的 MSR 并创建 0W 功耗传感器，
    // 这些值不能当成真实读数发布（否则界面会显示"⚡ 0W"而不是驱动横幅）。
    private const double MaxCpuTemperatureC = 150d;
    private const double MaxCpuPackagePowerW = 1000d;

    private Thread? _thread;
    private Computer? _computer;
    private volatile SensorState _state = SensorState.Idle;
    private int _intervalMs = 1000;
    private volatile int _generation;
    private bool _disposed;

    public SensorState State => _state;

    /// <summary>状态变化通知。可能在后台线程上触发，订阅方必须自行编组回 UI 线程。</summary>
    public event Action<SensorState>? StateChanged;

    /// <summary>新快照到达。同上，后台线程触发。</summary>
    public event Action<CpuSensorSnapshot>? SnapshotReady;

    /// <summary>
    /// 启动后台线程。幂等：已经 Initializing/Running 时直接返回。
    /// 这个方法本身不做任何 LHM 调用，保证 UI 线程永远不执行 LHM 代码。
    /// 调用方（CpuSensorViewModel／设置页）负责在调用前完成管理员权限检查——
    /// 本类不做权限判断，只负责"权限够的情况下，驱动是否真的在"这一层。
    /// </summary>
    public void Activate(int intervalMs = 1000)
    {
        if (_disposed) return;

        lock (_gate)
        {
            if (_state == SensorState.Initializing || _state == SensorState.Running)
                return;

            _intervalMs = Math.Max(250, intervalMs);
            _stop.Reset();

            int generation = ++_generation;

            SetState(SensorState.Initializing);

            _thread = new Thread(() => Loop(generation))
            {
                IsBackground = true,
                Name = "TaskMgrLite.LhmSensor",
                Priority = ThreadPriority.BelowNormal
            };
            _thread.Start();
        }
    }

    /// <summary>
    /// 停止轮询并释放驱动句柄。安全点：先确认线程已退出再 Close()，
    /// 避免和正在进行的 Update() 竞争同一个 Computer 实例。
    /// </summary>
    public void Deactivate()
    {
        Thread? thread;
        int generation;

        lock (_gate)
        {
            if (_state == SensorState.Idle)
                return;

            // 先推进 generation：即使下面的 Join 超时、线程仍卡在 Open() 里，
            // 线程在 Open() 返回后会先比对 generation，发现已经不是当前这一代，
            // 就直接 Close() 丢弃并返回，不会把这次已经放弃的 Deactivate()
            // 的 Idle 状态覆盖回 Running（见类注释）。
            generation = ++_generation;
            _stop.Set();
            thread = _thread;
            _thread = null;
        }

        // Join 不持锁：避免线程退出路径里需要拿 _gate 时死锁。
        if (thread is { IsAlive: true })
            thread.Join(2000);

        bool workerExited = thread is null || !thread.IsAlive;

        lock (_gate)
        {
            // 极端的并发 Deactivate/Activate 下，另一个调用可能已经把 generation
            // 推到更新的一代并接管了 _computer；不要再关闭别人的实例或覆盖状态。
            if (generation != _generation)
                return;

            if (workerExited)
            {
                try { _computer?.Close(); }
                catch { /* 关闭阶段异常不再上抛，驱动句柄按最大努力释放 */ }
                finally { _computer = null; }
            }
            // Join 超时说明线程可能卡在驱动调用里；宁可一次性泄漏这个 Computer 实例，
            // 也不要在它仍可能被占用时 Close() 造成释放后使用。

            SetState(SensorState.Idle);
        }
    }

    private void Loop(int generation)
    {
        // LHM 0.9.6 在 PawnIO 驱动缺失时不一定抛异常：PawnIo 的 CreateFile 失败会
        // 退化成一个不带句柄的实例，之后 MSR 读回全 0。等 Open()/Poll() 抛异常或
        // 显示 0°C/0W 都不可接受，所以先用 LHM 自己的 IsInstalled 明确判定一次。
        bool driverInstalled;
        try
        {
            driverInstalled = PawnIo.IsInstalled;
        }
        catch
        {
            driverInstalled = false;
        }

        if (!driverInstalled)
        {
            lock (_gate)
            {
                if (generation == _generation)
                    SetState(SensorState.DriverMissing);
            }
            return;
        }

        Computer? computer = null;
        try
        {
            computer = new Computer { IsCpuEnabled = true };
            computer.Open();
        }
        catch (Exception ex) when (LooksLikeMissingDriver(ex))
        {
            TryClose(computer);
            lock (_gate)
            {
                if (generation == _generation)
                    SetState(SensorState.DriverMissing);
            }
            return; // 线程在这里自然退出；没有驱动就不轮询
        }
        catch (Exception)
        {
            TryClose(computer);
            lock (_gate)
            {
                if (generation == _generation)
                    SetState(SensorState.Faulted);
            }
            return;
        }

        if (computer is null)
        {
            lock (_gate)
            {
                if (generation == _generation)
                    SetState(SensorState.Faulted);
            }
            return;
        }

        lock (_gate)
        {
            if (generation != _generation)
            {
                // 这次 Open() 已经"过期"：Deactivate() 在等待期间已经放弃并把状态设成了
                // Idle，generation 也已经前进。这里绝不能再发布状态或接管 _computer，
                // 否则会把已经放弃的 Idle 覆盖回 Running，留下一个没有工作线程维护的
                // "幽灵" Computer——这正是升级前必须重启整个程序才能恢复的死锁根因。
                // 直接 Close 这个过期实例并退出，不依赖任何人再来管理它的生命周期。
                try { computer.Close(); } catch { }
                return;
            }

            _computer = computer;
            SetState(SensorState.Running);
        }

        var clock = Stopwatch.StartNew();
        long next = 0;

        while (!_stop.IsSet && generation == _generation)
        {
            long now = clock.ElapsedMilliseconds;

            if (now < next)
            {
                _stop.Wait((int)Math.Min(next - now, 200));
                continue;
            }

            try
            {
                Poll(computer, generation);
            }
            catch
            {
                // 单次轮询失败不致命：发布一个 Invalid 快照，下一拍重试。
                PublishInvalid(generation);
            }

            next += _intervalMs;
            if (now - next > 2000)
                next = now + _intervalMs;
        }

        // Deactivate() 负责 Close()；这里只退出循环，不碰 computer 的生命周期，
        // 避免和 Deactivate() 的清理路径重复释放。
    }

    private void Poll(Computer computer, int generation)
    {
        double? temp = null;
        double? power = null;

        foreach (IHardware hardware in computer.Hardware)
        {
            if (hardware.HardwareType != HardwareType.Cpu)
                continue;

            hardware.Update();

            foreach (ISensor sensor in hardware.Sensors)
            {
                if (sensor.Value is not float value || float.IsNaN(value) || float.IsInfinity(value))
                    continue;

                // 多核传感器里取 Package 级别：名字含 "Package" 的温度/功耗项，
                // 和任务管理器/HWInfo 的口径一致；取不到就回退到第一个同类型传感器。
                // 0/负数/超物理上限一律跳过，避免把驱动缺失时的全 0 MSR 当成有效读数。
                if (sensor.SensorType == SensorType.Temperature)
                {
                    if (value <= 0 || value >= MaxCpuTemperatureC)
                        continue;

                    bool isPackage = sensor.Name.Contains("Package", StringComparison.OrdinalIgnoreCase);
                    if (temp is null || isPackage)
                        temp = value;
                }
                else if (sensor.SensorType == SensorType.Power)
                {
                    if (value <= 0 || value >= MaxCpuPackagePowerW)
                        continue;

                    bool isPackage = sensor.Name.Contains("Package", StringComparison.OrdinalIgnoreCase);
                    if (power is null || isPackage)
                        power = value;
                }
            }
        }

        var snapshot = new CpuSensorSnapshot
        {
            Valid = temp is not null || power is not null,
            TemperatureC = temp,
            PackagePowerW = power
        };

        // Deactivate() 可能在这一拍 Update() 期间已经放弃等待（Join 超时）并把
        // generation 推进到下一代；这时候旧线程不能再发布快照，否则 UI 会在
        // 已经关闭/重新开启之后收到上一代的数据。
        if (generation != _generation)
            return;

        SnapshotReady?.Invoke(snapshot);
    }

    private void PublishInvalid(int generation)
    {
        var snapshot = new CpuSensorSnapshot { Valid = false };

        if (generation != _generation)
            return;

        SnapshotReady?.Invoke(snapshot);
    }

    private static void TryClose(Computer? computer)
    {
        try { computer?.Close(); }
        catch { /* 初始化失败路径上的释放按最大努力处理，不覆盖原始异常 */ }
    }

    /// <summary>
    /// 判断 Open() 失败是否因为 PawnIO 驱动未安装/未签名/被拒绝加载（而不是其它初始化失败）。
    ///
    /// 主判定已改为 <see cref="PawnIo.IsInstalled"/>（LHM 0.9.6 在驱动缺失时不保证抛异常）；
    /// 这里只作为异常路径的兜底。0.9.6 起 LHM 的驱动后端是 PawnIO（见 pawnio.eu），不再是
    /// 旧版的 WinRing0/inpout。关键字/异常类型匹配仍是基于公开资料的最佳努力，不是已验证的
    /// 事实——判断过宽只会把 DriverMissing 误判成 Faulted（文案不够精确，但同样降级隐藏）。
    /// </summary>
    private static bool LooksLikeMissingDriver(Exception ex)
    {
        string msg = ex.Message ?? string.Empty;

        if (msg.Contains("PawnIO", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("pawn", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("driver", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("service", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // 驱动文件/服务不存在时常见的具体异常类型；Win32Exception 的
        // ERROR_FILE_NOT_FOUND (2) / ERROR_SERVICE_DOES_NOT_EXIST (1060) 是
        // "服务未安装"的典型信号，HResult 的低 16 位对应 Win32 错误码。
        if (ex is DllNotFoundException || ex is FileNotFoundException)
            return true;

        if (ex is System.ComponentModel.Win32Exception win32)
        {
            int code = win32.NativeErrorCode;
            if (code == 2 || code == 1060)
                return true;
        }

        return false;
    }

    private void SetState(SensorState state)
    {
        _state = state;
        StateChanged?.Invoke(state);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Deactivate();

        // 不 Dispose _stop：如果 Join 超时，旧线程仍可能卡在 _stop.Wait/IsSet 里，
        // 释放事件会让后台线程抛 ObjectDisposedException（未观察的线程异常会直接
        // 终止进程）。ManualResetEventSlim 很小，按“关闭阶段宁可一次性泄漏”的
        // 既有策略保留它。
    }
}
