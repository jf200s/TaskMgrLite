namespace TaskMgrLite.Core;

/// <summary>
/// 列表键盘导航的纯逻辑：PageUp/PageDown 目标索引计算、首字母 type-ahead 匹配。
/// 覆盖 Core/ListNavigation.cs 和 Core/TypeAheadMatcher.cs，不碰任何 WPF 类型——
/// 真正的 ScrollIntoView/容器虚拟化接线在 Views/ProcessListKeyboardNavigation.cs，
/// 只能靠 scripts/test-*.ps1 之类的真机 UI 自动化覆盖，不在这里测。
/// </summary>
public static partial class SelfTest
{
    private static void PageIndexClampsAtBoundaries()
    {
        Equal(0, ListNavigation.PageIndex(2, 10, 5, -1), "page up clamps at 0 when it would go negative");
        Equal(9, ListNavigation.PageIndex(7, 10, 5, 1), "page down clamps at the last index");
        Equal(-1, ListNavigation.PageIndex(0, 0, 5, 1), "empty list has no target");
    }

    private static void PageIndexMovesByPageSize()
    {
        Equal(7, ListNavigation.PageIndex(2, 20, 5, 1), "page down moves forward by the page size");
        Equal(2, ListNavigation.PageIndex(7, 20, 5, -1), "page up moves back by the page size");
    }

    private static void ComputePageSizeHasSaneFallback()
    {
        Equal(1, ListNavigation.ComputePageSize(0, 24), "zero viewport still returns at least one row");
        Equal(4, ListNavigation.ComputePageSize(100, 24), "viewport divided by row height, rounded down");
        True(ListNavigation.ComputePageSize(100, 0) >= 1, "invalid row height falls back without throwing");
    }

    private static void TypeAheadAppendResetsAfterTimeout()
    {
        string buffer = TypeAheadMatcher.AppendChar(string.Empty, 'a', lastKeystrokeMs: 0, nowMs: 1000);
        EqualText("a", buffer, "first keystroke starts the buffer");

        buffer = TypeAheadMatcher.AppendChar(buffer, 'b', lastKeystrokeMs: 1000, nowMs: 1500);
        EqualText("ab", buffer, "keystroke inside the 1s window extends the buffer");

        buffer = TypeAheadMatcher.AppendChar(buffer, 'c', lastKeystrokeMs: 1500, nowMs: 3000);
        EqualText("c", buffer, "keystroke after the 1s window starts a brand new buffer");
    }

    private static void TypeAheadFindMatchWrapsFromCurrentPosition()
    {
        string[] names = { "alpha.exe", "bravo.exe", "another.exe", "zeta.exe" };

        Equal(2, TypeAheadMatcher.FindMatch(names, 0, "a") ?? -1,
            "search starts after the current index, so index 0 itself is skipped on the first pass");
        Equal(0, TypeAheadMatcher.FindMatch(names, 2, "a") ?? -1,
            "wraps back to the top when nothing matches after the current index");
        True(TypeAheadMatcher.FindMatch(names, 0, "zz") is null, "no match anywhere returns null");
    }

    private static void TypeAheadFindMatchIsCaseInsensitiveAndMultiChar()
    {
        string[] names = { "chrome.exe", "Code.exe", "cmd.exe" };

        Equal(1, TypeAheadMatcher.FindMatch(names, 0, "CO") ?? -1, "case-insensitive prefix match");
        Equal(2, TypeAheadMatcher.FindMatch(names, 1, "cm") ?? -1, "a longer prefix narrows to the right row");
    }

    private static void TypeAheadFindMatchHandlesNoSelection()
    {
        string[] names = { "alpha.exe", "bravo.exe" };

        Equal(0, TypeAheadMatcher.FindMatch(names, -1, "a") ?? -1,
            "no selection (-1) starts the search from the top");
    }
}
