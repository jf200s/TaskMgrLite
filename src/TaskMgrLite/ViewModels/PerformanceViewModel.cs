using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using TaskMgrLite.Core;

namespace TaskMgrLite.ViewModels;

/// <summary>
/// 性能页 ViewModel。
///
/// 线程模型：
///   - 后台 BelowNormal 线程按自定义间隔调 MetricsCollector.Sample()，只把结构体写进 _latest；
///   - UI 线程 DispatcherTimer 用同一间隔取最新快照，更新文字和 PointCollection；
///   - 采样线程不碰任何 WPF 对象，UI 线程不做 P/Invoke。
///
/// 点集只在字段初始化时 new 一次；之后只移动 Point 和改索引，不创建新集合。
/// </summary>
public sealed class PerformanceViewModel : ObservableObject, IDisposable
{
    private const int HistoryLength = 60;
    private const double ChartHeight = 64;
    private const double ChartStepX = 10;

    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _uiTimer;
    private readonly object _gate = new();

    private readonly double[] _cpuSamples = new double[HistoryLength];
    private readonly double[] _diskReadSamples = new double[HistoryLength];
    private readonly double[] _diskWriteSamples = new double[HistoryLength];
    private readonly double[] _rxSamples = new double[HistoryLength];
    private readonly double[] _txSamples = new double[HistoryLength];
    private readonly double[] _gpuSamples = new double[HistoryLength];

    private MetricsSession? _session;
    private long _sessionGeneration;
    private MetricsSnapshot _latest;
    private long _appliedSequence;
    private int _intervalMs;
    private bool _isActive;
    private bool _unavailable;
    private bool _disposed;

    private string _cpuText = "—";
    private string _memoryText = "—";
    private string _memorySubText = "已提交 —";
    private string _memorySpeedText = "速度 —";
    private string _diskReadText = "读 —";
    private string _diskWriteText = "写 —";
    private string _networkRxText = "↓ —";
    private string _networkTxText = "↑ —";
    private string _gpuNameText = "未检测到硬件适配器";
    private string _gpuUsageText = "N/A";
    private string _gpuScaleText = "量程 0–100%";
    private string _gpuMemoryText = "—";
    private string _statusText = "未启动";
    private string _windowLabel = "占用率 · 60 秒";

    public PerformanceViewModel(
        Dispatcher dispatcher,
        int intervalMs = AppSettings.DefaultPerformanceIntervalMs)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _intervalMs = AppSettings.NormalizeInterval(intervalMs, AppSettings.DefaultPerformanceIntervalMs);

        _uiTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(_intervalMs)
        };
        _uiTimer.Tick += OnUiTick;
        WindowLabel = "占用率 · " + PollingRate.FormatDuration(_intervalMs * HistoryLength);
    }

    // 点集只在这里创建一次。X 固定为 0..59，Y 为 0..100 的归一化坐标。
    public PointCollection CpuPoints { get; } = CreatePoints();
    public PointCollection DiskReadPoints { get; } = CreatePoints();
    public PointCollection DiskWritePoints { get; } = CreatePoints();
    public PointCollection NetworkRxPoints { get; } = CreatePoints();
    public PointCollection NetworkTxPoints { get; } = CreatePoints();
    public PointCollection GpuUsagePoints { get; } = CreatePoints();

    public bool IsActive => _isActive;
    public int IntervalMs => _intervalMs;
    public string WindowLabel { get => _windowLabel; private set => Set(ref _windowLabel, value); }

    /// <summary>折线数据已重填。Polyline 不会自动监听 PointCollection 的元素替换，
    /// 由 View 在事件里对每个线段调用 InvalidateVisual。</summary>
    public event Action? ChartUpdated;

    public string CpuText
    {
        get => _cpuText;
        private set => Set(ref _cpuText, value);
    }

    public string MemoryText
    {
        get => _memoryText;
        private set => Set(ref _memoryText, value);
    }

    public string MemorySubText
    {
        get => _memorySubText;
        private set => Set(ref _memorySubText, value);
    }

    public string MemorySpeedText
    {
        get => _memorySpeedText;
        private set => Set(ref _memorySpeedText, value);
    }

    public string DiskReadText
    {
        get => _diskReadText;
        private set => Set(ref _diskReadText, value);
    }

    public string DiskWriteText
    {
        get => _diskWriteText;
        private set => Set(ref _diskWriteText, value);
    }

    public string NetworkRxText
    {
        get => _networkRxText;
        private set => Set(ref _networkRxText, value);
    }

    public string NetworkTxText
    {
        get => _networkTxText;
        private set => Set(ref _networkTxText, value);
    }

    public string GpuNameText
    {
        get => _gpuNameText;
        private set => Set(ref _gpuNameText, value);
    }

    public string GpuMemoryText
    {
        get => _gpuMemoryText;
        private set => Set(ref _gpuMemoryText, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => Set(ref _statusText, value);
    }

    public string GpuUsageText
    {
        get => _gpuUsageText;
        private set => Set(ref _gpuUsageText, value);
    }

    /// <summary>GPU 折线的 Y 轴满量程（动态量程 = 近 20 秒峰值 × 1.2）。
    /// 曲线高度是相对量程的，必须显示绝对刻度，否则用户会把 25% 看成 100%。</summary>
    public string GpuScaleText
    {
        get => _gpuScaleText;
        private set => Set(ref _gpuScaleText, value);
    }

    // 整卡占用率取所有引擎的最大值，不求和；所以 NVENC 忙时总体会高于 3D，与任务管理器一致。
    public string GpuUsageNote => "整卡取各引擎（3D / Copy / Video…）最大值，与任务管理器一致";
    public string GpuMemoryNote => "全系统专用显存（DXCore），不是本进程口径";

    /// <summary>修改采样/刷新间隔（毫秒）：运行中立即调整采样会话与 UI 定时器，越界值夹到 [Min, Max]。</summary>
    public void SetInterval(int intervalMs)
    {
        int normalized = AppSettings.NormalizeInterval(intervalMs, AppSettings.DefaultPerformanceIntervalMs);
        if (normalized == _intervalMs)
            return;

        _intervalMs = normalized;
        _uiTimer.Interval = TimeSpan.FromMilliseconds(normalized);
        UpdateWindowLabels();
        _session?.SetInterval(normalized);
    }

    public void Activate()
    {
        if (_disposed || _unavailable || _isActive)
            return;

        _isActive = true;
        OnPropertyChanged(nameof(IsActive));

        _appliedSequence = 0;
        ResetHistory();
        long generation = ++_sessionGeneration;
        lock (_gate)
            _latest = default;

        var collector = new MetricsCollector();
        var session = new MetricsSession(
            collector.Sample,
            snapshot =>
            {
                lock (_gate)
                {
                    // 旧会话退出前若还有一帧迟到结果，不允许覆盖新会话的快照。
                    if (generation == _sessionGeneration)
                        _latest = snapshot;
                }
            },
            collector.Dispose,
            _intervalMs);
        _session = session;
        session.Start();
        _uiTimer.Start();
        UpdateWindowLabels();
        Log.WriteLine("[perf] activate");
    }

    /// <summary>假数据模式：不启动真实采集，只显示说明。</summary>
    public void ShowUnavailable(string message)
    {
        _unavailable = true;
        Deactivate();
        StatusText = message;
    }

    public void Deactivate()
    {
        if (!_isActive)
            return;

        _isActive = false;
        OnPropertyChanged(nameof(IsActive));

        _uiTimer.Stop();
        _sessionGeneration++;

        MetricsSession? session = _session;
        _session = null;

        // Stop() 只发取消信号，Join 和资源释放在会话自己的后台线程完成，不阻塞 UI。
        session?.Stop();
        StatusText = "已停止";
        Log.WriteLine("[perf] deactivate requested");
    }

    private void UpdateWindowLabels()
    {
        string window = PollingRate.FormatDuration(_intervalMs * HistoryLength);
        WindowLabel = "占用率 · " + window;

        if (_isActive)
        {
            StatusText = $"{PollingRate.FormatHz(_intervalMs)} 采集 · " +
                $"{PollingRate.FormatSeconds(_intervalMs)} 刷新 · {window}窗口";
        }
    }

    private void OnUiTick(object? sender, EventArgs e)
    {
        if (!_isActive)
            return;

        MetricsSnapshot snapshot;
        lock (_gate)
            snapshot = _latest;

        if (snapshot.Sequence <= _appliedSequence)
            return;

        _appliedSequence = snapshot.Sequence;
        Apply(snapshot);
    }

    private void Apply(MetricsSnapshot s)
    {
        // 每个采样 tick 直接进入历史窗口，并在同一个 tick 刷新文本与折线。
        Push(_cpuSamples, s.CpuValid ? s.CpuUsagePercent : _cpuSamples[^1]);
        Push(_diskReadSamples, s.DiskValid ? s.DiskReadBytesPerSec : _diskReadSamples[^1]);
        Push(_diskWriteSamples, s.DiskValid ? s.DiskWriteBytesPerSec : _diskWriteSamples[^1]);
        Push(_rxSamples, s.NetworkValid ? s.NetworkRxBytesPerSec : _rxSamples[^1]);
        Push(_txSamples, s.NetworkValid ? s.NetworkTxBytesPerSec : _txSamples[^1]);
        Push(_gpuSamples, s.GpuUtilizationValid ? s.GpuUtilizationPercent : _gpuSamples[^1]);

        CpuText = s.CpuValid ? $"{s.CpuUsagePercent:0.0}%" : "—";

        MemoryText = s.MemoryValid
            ? $"{FormatBytes(s.UsedPhysicalBytes)} / {FormatBytes(s.TotalPhysicalBytes)}"
            : "—";

        MemorySubText = s.CommitValid
            ? $"已提交 {FormatBytes(s.CommittedBytes)} / {FormatBytes(s.CommitLimitBytes)} · 缓存 {FormatBytes(s.SystemCacheBytes)}"
            : "已提交 —";

        MemorySpeedText = s.MemorySpeedValid
            ? $"{s.MemorySpeedMtS} MT/s · {s.MemoryModuleCount} 条"
            : "速度 —";

        DiskReadText = s.DiskValid ? "读 " + FormatRate(s.DiskReadBytesPerSec) : "读 —";
        DiskWriteText = s.DiskValid ? "写 " + FormatRate(s.DiskWriteBytesPerSec) : "写 —";
        NetworkRxText = s.NetworkValid ? "↓ " + FormatRate(s.NetworkRxBytesPerSec) : "↓ —";
        NetworkTxText = s.NetworkValid ? "↑ " + FormatRate(s.NetworkTxBytesPerSec) : "↑ —";

        GpuNameText = string.IsNullOrEmpty(s.GpuName) ? "未检测到硬件适配器" : s.GpuName!;
        GpuUsageText = s.GpuUtilizationValid ? $"{s.GpuUtilizationPercent:0.0}%" : "N/A";
        GpuMemoryText = s.GpuMemoryValid
            ? $"{FormatBytes(s.GpuDedicatedUsedBytes)} / {FormatBytes(s.GpuDedicatedTotalBytes)}"
            : "—";

        const double headroom = 1.2;

        double cpuMax = Math.Max(1, MaxRecent(_cpuSamples, 20) * headroom);
        double diskMax = Math.Max(1, Math.Max(MaxRecent(_diskReadSamples, 20), MaxRecent(_diskWriteSamples, 20)) * headroom);
        double netMax = Math.Max(1, Math.Max(MaxRecent(_rxSamples, 20), MaxRecent(_txSamples, 20)) * headroom);

        Fill(CpuPoints, _cpuSamples, cpuMax);
        Fill(DiskReadPoints, _diskReadSamples, diskMax);
        Fill(DiskWritePoints, _diskWriteSamples, diskMax);
        Fill(NetworkRxPoints, _rxSamples, netMax);
        Fill(NetworkTxPoints, _txSamples, netMax);

        // 和 CPU 一样用近 20 秒峰值 ×1.2 的动态量程：空闲时也能看出起伏。
        // GPU 占用率上限是 100%，量程不再往上放，避免出现 0–120% 这种刻度。
        // 曲线高度是相对量程的，所以卡片上必须同时显示量程（GpuScaleText）。
        double gpuMax = Math.Min(100, Math.Max(1, MaxRecent(_gpuSamples, 20) * headroom));
        Fill(GpuUsagePoints, _gpuSamples, gpuMax);
        GpuScaleText = $"量程 0–{gpuMax:0}%";

        ChartUpdated?.Invoke();
    }

    private void ResetHistory()
    {
        Array.Clear(_cpuSamples, 0, _cpuSamples.Length);
        Array.Clear(_diskReadSamples, 0, _diskReadSamples.Length);
        Array.Clear(_diskWriteSamples, 0, _diskWriteSamples.Length);
        Array.Clear(_rxSamples, 0, _rxSamples.Length);
        Array.Clear(_txSamples, 0, _txSamples.Length);
        Array.Clear(_gpuSamples, 0, _gpuSamples.Length);

        ResetPoints(CpuPoints);
        ResetPoints(DiskReadPoints);
        ResetPoints(DiskWritePoints);
        ResetPoints(NetworkRxPoints);
        ResetPoints(NetworkTxPoints);
        ResetPoints(GpuUsagePoints);
    }

    private static PointCollection CreatePoints()
    {
        var points = new PointCollection(HistoryLength);

        for (int i = 0; i < HistoryLength; i++)
            points.Add(new Point(i * ChartStepX, ChartHeight));

        return points;
    }

    private static void ResetPoints(PointCollection points)
    {
        for (int i = 0; i < points.Count; i++)
            points[i] = new Point(i * ChartStepX, ChartHeight);
    }

    private static void Push(double[] samples, double value)
    {
        for (int i = 0; i < samples.Length - 1; i++)
            samples[i] = samples[i + 1];

        samples[^1] = value;
    }

    private static double MaxRecent(double[] samples, int count)
    {
        double max = 0;
        int start = Math.Max(0, samples.Length - count);

        for (int i = start; i < samples.Length; i++)
        {
            if (samples[i] > max)
                max = samples[i];
        }

        return max;
    }

    // 只改已有 Point 的 Y，不新建 PointCollection。
    private static void Fill(PointCollection points, double[] samples, double max)
    {
        for (int i = 0; i < points.Count && i < samples.Length; i++)
            points[i] = new Point(i * ChartStepX, Scale(samples[i], max, ChartHeight));
    }

    private static double Scale(double value, double max, double height)
    {
        if (max <= 0 || double.IsNaN(value))
            return height;

        double y = height - value / max * height;

        if (y < 0) return 0;
        if (y > height) return height;
        return y;
    }

    private static string FormatRate(double bytesPerSec)
    {
        if (double.IsNaN(bytesPerSec) || bytesPerSec < 0)
            return "—";

        return FormatBytes((ulong)bytesPerSec) + "/s";
    }

    private static string FormatBytes(ulong bytes)
    {
        if (bytes >= 1UL << 30)
            return $"{bytes / (double)(1UL << 30):0.0} GB";

        if (bytes >= 1UL << 20)
            return $"{bytes / (double)(1UL << 20):0.0} MB";

        if (bytes >= 1UL << 10)
            return $"{bytes / 1024.0:0.0} KB";

        return $"{bytes} B";
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        Deactivate();
        _disposed = true;
        _uiTimer.Tick -= OnUiTick;
    }
}
