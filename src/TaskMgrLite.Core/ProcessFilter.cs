namespace TaskMgrLite.Core;

/// <summary>
/// 纯字符串过滤，不依赖 WPF，方便测试工程。
/// 搜索统一匹配映像名 / 文件描述 / PID 子串；名称与描述大小写不敏感，空查询匹配全部。
/// </summary>
public static class ProcessFilter
{
    public static bool Matches(string name, uint pid, string? description, string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return true;

        return name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (description is not null && description.Contains(query, StringComparison.OrdinalIgnoreCase))
            || MatchesPid(pid, query);
    }

    private static bool MatchesPid(uint pid, string query)
    {
        Span<char> buffer = stackalloc char[10];
        return pid.TryFormat(buffer, out int written) &&
            buffer[..written].IndexOf(query.AsSpan(), StringComparison.Ordinal) >= 0;
    }
}
