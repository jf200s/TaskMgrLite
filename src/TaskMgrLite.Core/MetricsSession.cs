using System.Diagnostics;

namespace TaskMgrLite.Core;

/// <summary>
/// 性能页一轮采集会话：独占自己的线程、停止信号与资源释放委托。
/// Stop() 只发信号并立即返回，由后台线程等待 worker 退出后再释放资源；
/// 因此快速切走再切回时，旧会话不会被 Reset 复活，也不会碰到新会话的 collector。
/// </summary>
internal sealed class MetricsSession
{
    private const int JoinTimeoutMs = 2000;

    private readonly Func<MetricsSnapshot> _sample;
    private readonly Action<MetricsSnapshot> _onSample;
    private readonly Action _disposeResources;
    private readonly int _tickMs;
    private readonly ManualResetEventSlim _stop = new(false);
    private readonly Thread _thread;

    private int _stopStarted;

    public MetricsSession(
        Func<MetricsSnapshot> sample,
        Action<MetricsSnapshot> onSample,
        Action disposeResources,
        int tickMs = 1000)
    {
        _sample = sample;
        _onSample = onSample;
        _disposeResources = disposeResources;
        _tickMs = tickMs;

        _thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "TaskMgrLite.Metrics",
            Priority = ThreadPriority.BelowNormal
        };
    }

    public void Start() => _thread.Start();

    public void Stop()
    {
        if (Interlocked.Exchange(ref _stopStarted, 1) != 0)
            return;

        _stop.Set();
        new Thread(FinishStop)
        {
            IsBackground = true,
            Name = "TaskMgrLite.MetricsDispose"
        }.Start();
    }

    private void Loop()
    {
        Log.WriteLine("[perf] loop start");
        var clock = Stopwatch.StartNew();
        long next = 0;

        while (!_stop.IsSet)
        {
            long now = clock.ElapsedMilliseconds;

            if (now < next)
            {
                _stop.Wait((int)Math.Min(next - now, 200));
                continue;
            }

            MetricsSnapshot snapshot;
            try
            {
                snapshot = _sample();
            }
            catch (Exception ex)
            {
                Log.WriteLine("[perf] sample failed " + ex.Message);
                next = now + _tickMs;
                continue;
            }

            if (_stop.IsSet)
                break;

            try { _onSample(snapshot); }
            catch (Exception ex) { Log.WriteLine("[perf] publish failed " + ex.Message); }

            next += _tickMs;
            if (now - next > 2000)
                next = now + _tickMs;
        }

        Log.WriteLine("[perf] loop exit");
    }

    private void FinishStop()
    {
        if (_thread.IsAlive)
            _thread.Join(JoinTimeoutMs);

        // Join 超时说明 worker 仍可能碰 _stop 或非托管缓冲：宁可一次性泄漏，也不冒 UAF。
        bool workerExited = !_thread.IsAlive;
        bool disposed = ProcessCollector.SafeDispose(workerExited, () =>
        {
            _disposeResources();
            _stop.Dispose();
        });

        if (!disposed)
            Log.WriteLine("[perf] dispose timeout; leaving session resources to process exit");
    }
}
