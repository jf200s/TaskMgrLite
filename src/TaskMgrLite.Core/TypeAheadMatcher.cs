namespace TaskMgrLite.Core;

/// <summary>
/// 首字母 type-ahead 的纯逻辑：缓冲区在 1 秒内继续敲字符就追加成多字符前缀
/// （按 A 再按 B 变成按 "AB" 搜索），超过 1 秒重新开始，只记这一个新字符。
/// 匹配不区分大小写，从“当前选中行之后”开始找、绕到列表头再找一圈——这样
/// 重复敲同一个字母会在同前缀的多个命中之间循环，而不是卡在第一个不动。
/// 不碰任何 WPF 类型，可被 --selftest 直接覆盖。
/// </summary>
public static class TypeAheadMatcher
{
    public const long ResetIntervalMs = 1000;

    /// <summary>
    /// 把一个新字符追加进缓冲区。距离上次按键超过 <see cref="ResetIntervalMs"/>
    /// （或这是第一次按键，lastKeystrokeMs == 0）视为新的一轮，缓冲区只保留这一个字符。
    /// </summary>
    public static string AppendChar(string buffer, char c, long lastKeystrokeMs, long nowMs)
    {
        bool expired = lastKeystrokeMs == 0 || nowMs - lastKeystrokeMs > ResetIntervalMs;
        return expired ? c.ToString() : buffer + c;
    }

    /// <summary>
    /// 从 currentIndex 的下一行开始找第一个以 query 为前缀（忽略大小写）的名字，
    /// 找不到就绕回列表头继续找，整整一圈（最多 names.Count 步，含 currentIndex
    /// 自己作为最后一个候选）都没有命中才返回 null。
    /// </summary>
    public static int? FindMatch(IReadOnlyList<string> names, int currentIndex, string query)
    {
        if (names.Count == 0 || query.Length == 0)
            return null;

        for (int step = 1; step <= names.Count; step++)
        {
            int index = Mod(currentIndex + step, names.Count);
            if (names[index].StartsWith(query, StringComparison.OrdinalIgnoreCase))
                return index;
        }

        return null;
    }

    private static int Mod(int value, int modulus)
    {
        int m = value % modulus;
        return m < 0 ? m + modulus : m;
    }
}
