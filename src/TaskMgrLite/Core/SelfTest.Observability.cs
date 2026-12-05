namespace TaskMgrLite.Core;

/// <summary>
/// 可观测性相关的纯逻辑：枚举失败日志节流、端口表状态聚合。
/// 只覆盖判断逻辑本身，不依赖线程、日志文件或真实网络表。
/// </summary>
public static partial class SelfTest
{
    private static void EnumFailureLogThrottle()
    {
        var policy = new EnumFailureLogPolicy();

        True(policy.ShouldLogFailure(1_000), "first failure logs immediately");
        True(policy.IsFailing, "policy latches the failure");
        True(!policy.ShouldLogFailure(1_001), "second failure inside the window is silent");
        True(!policy.ShouldLogFailure(10_999), "failure just before 10s is silent");
        True(policy.ShouldLogFailure(11_000), "repeat failure at 10s logs once");
        True(!policy.ShouldLogFailure(11_001), "failure right after a repeat stays silent");

        True(policy.OnSuccess(), "recovery from a failure logs once");
        True(!policy.OnSuccess(), "later successes stay silent");
        True(!policy.IsFailing, "policy leaves the failing state");

        True(policy.ShouldLogFailure(20_000), "a new failure after recovery logs immediately");
    }

    private static void PortStatusAggregation()
    {
        Equal((int)PortQueryStatus.Ok,
            (int)PortReader.ResolveStatus(3, denied: false, error: false), "rows without failure is ok");
        Equal((int)PortQueryStatus.Partial,
            (int)PortReader.ResolveStatus(3, denied: true, error: false), "denied table with rows is partial");
        Equal((int)PortQueryStatus.Partial,
            (int)PortReader.ResolveStatus(3, denied: false, error: true), "failed table with rows is partial");
        Equal((int)PortQueryStatus.NoData,
            (int)PortReader.ResolveStatus(0, denied: false, error: false), "no rows and no failure is no data");
        Equal((int)PortQueryStatus.AccessDenied,
            (int)PortReader.ResolveStatus(0, denied: true, error: false), "only denials are access denied");
        Equal((int)PortQueryStatus.Error,
            (int)PortReader.ResolveStatus(0, denied: false, error: true), "only failures are an error");
        Equal((int)PortQueryStatus.Error,
            (int)PortReader.ResolveStatus(0, denied: true, error: true), "error wins over denial when there are no rows");
    }
}
