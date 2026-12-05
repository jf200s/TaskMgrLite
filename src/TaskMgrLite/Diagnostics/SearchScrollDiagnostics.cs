using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TaskMgrLite.Core;
using TaskMgrLite.ViewModels;

namespace TaskMgrLite.Diagnostics;

/// <summary>
/// UI 回归：把虚拟化列表滚到中部，再应用搜索，断言首项重新可见且计数是过滤后的值。
/// 另有一个首屏恢复模式：以保存的 UU 搜索启动，断言第一屏就有可见结果。
/// 这不是合成单测——它跑真实 MainWindow、真实 ListView 虚拟化和真实 150ms 防抖。
/// </summary>
public static class SearchScrollDiagnostics
{
    /// <summary>保证匹配不到任何进程的搜索词：进程名里不会出现，带非数字字符也不会撞上 PID。</summary>
    internal const string NoMatchTerm = "__taskmgr_no_such_process__";

    public static async void Run(MainWindow window, MainViewModel vm, bool restoreFirstScreen, bool expectEmpty, string term)
    {
        int failed = 1;
        string reason = "unknown";

        // empty 模式要断言 0 行，兜底词必须是无匹配词；用 svchost 会断言 84 行等于 0 行。
        term = string.IsNullOrWhiteSpace(term) ? (expectEmpty ? NoMatchTerm : "svchost") : term;

        try
        {
            if (!await WaitForDataAsync(vm, window, TimeSpan.FromSeconds(15)))
            {
                reason = "no-data";
                return;
            }

            if (restoreFirstScreen)
            {
                failed = Check(restoreFirstScreen: true, window, vm, term, out reason);
                return;
            }

            ScrollViewer? scroll = MainWindow.FindScrollViewer(window.ProcessList);
            if (scroll is null)
            {
                reason = "no-scrollviewer";
                return;
            }

            scroll.ScrollToEnd();
            await Task.Delay(500);

            if (scroll.VerticalOffset <= 0)
            {
                reason = "scroll-not-applied";
                Log.WriteLine($"[diag-search] scroll offset stayed {scroll.VerticalOffset:0.##}");
                return;
            }

            int total = vm.Rows.Count;
            Log.WriteLine($"[diag-search] scrolled offset={scroll.VerticalOffset:0.##} total={total}");

            vm.SearchText = term;
            await Task.Delay(900);   // 150ms 防抖 + 过滤 + 布局

            failed = expectEmpty
                ? CheckEmpty(window, vm, out reason)
                : Check(restoreFirstScreen: false, window, vm, term, out reason);
        }
        catch (Exception ex)
        {
            Log.WriteLine("[diag-search] EXCEPTION " + ex);
            reason = "exception";
        }
        finally
        {
            Log.WriteLine($"[diag-search] result={(failed == 0 ? "PASS" : "FAIL")} reason={reason}");
            Log.Flush();
            Application.Current.Shutdown(failed);
        }
    }

    private static int CheckEmpty(MainWindow window, MainViewModel vm, out string reason)
    {
        reason = "";
        int filtered = vm.VisibleCount;
        int items = window.ProcessList.Items.Count;
        bool emptyFlag = vm.IsEmptySearchResult;
        string countText = vm.CountText;
        bool ok = filtered == 0 && items == 0 && emptyFlag && countText.StartsWith("0 ", StringComparison.Ordinal);

        Log.WriteLine($"[diag-search] mode=empty filtered={filtered} items={items} " +
                      $"countText=\"{countText}\" emptyState={emptyFlag}");

        if (!ok)
        {
            reason = filtered != 0 ? "expected-zero" : (!emptyFlag ? "empty-state-off" : "count-text");
            return 1;
        }
        return 0;
    }

    private static int Check(bool restoreFirstScreen, MainWindow window, MainViewModel vm, string term, out string reason)
    {
        reason = "";
        int filtered = vm.VisibleCount;
        // 总数取过滤前的进程数：树形下搜索不再切平铺，Rows 本身就是匹配集合。
        int total = vm.TotalCount;

        ListViewItem? first = window.ProcessList.ItemContainerGenerator.ContainerFromIndex(0) as ListViewItem;
        bool firstVisible = first is not null && first.IsVisible;
        ScrollViewer? scroll = MainWindow.FindScrollViewer(window.ProcessList);
        double offset = scroll?.VerticalOffset ?? -1;
        string countText = vm.CountText;

        string firstText = "";
        if (window.ProcessList.Items.Count > 0 && window.ProcessList.Items[0] is ProcessRowViewModel row)
            firstText = row.Name;

        bool matches = firstText.Contains(term, StringComparison.OrdinalIgnoreCase);
        bool countOk = countText.StartsWith($"{filtered} ", StringComparison.Ordinal) && filtered < total;
        bool visibleOk = filtered > 0 && firstVisible && matches && offset <= 0.5;

        Log.WriteLine(
            $"[diag-search] mode={(restoreFirstScreen ? "restore" : "scroll")} total={total} filtered={filtered} " +
            $"countText=\"{countText}\" offset={offset:0.##} first=\"{firstText}\" " +
            $"firstVisible={firstVisible} matches={matches} countOk={countOk}");

        if (filtered <= 0) { reason = "no-match"; return 1; }
        if (!countOk) { reason = "count-text"; return 1; }
        if (!visibleOk) { reason = firstVisible ? "first-not-target" : "first-not-realized"; return 1; }
        return 0;
    }

    private static async Task<bool> WaitForDataAsync(MainViewModel vm, MainWindow window, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            window.UpdateLayout();
            if (vm.Rows.Count >= 50 && window.ProcessList.Items.Count > 0)
                return true;
            await Task.Delay(100);
        }

        Log.WriteLine($"[diag-search] timeout waiting for data rows={vm.Rows.Count} items={window.ProcessList.Items.Count}");
        return false;
    }
}
