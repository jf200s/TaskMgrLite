using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using TaskMgrLite.ViewModels;

namespace TaskMgrLite.Core;


/// <summary>
/// 端口列表 Diff：无变化零事件、状态原地更新、增删与移动。
/// </summary>
public static partial class SelfTest
{
    private static void NetworkPortDiffSilentWhenUnchanged()
    {
        var target = new ObservableCollection<NetworkPortRowViewModel>();
        var byKey = new Dictionary<PortKey, NetworkPortRowViewModel>();
        var desiredKeys = new HashSet<PortKey>();
        var names = new Dictionary<uint, string> { [10] = "chrome.exe" };

        PortEntry[] desired =
        {
            PortEntryOf("TCP4", "127.0.0.1:443", "10.0.0.1:5000", "ESTABLISHED", 10, 443, 5000),
            PortEntryOf("UDP4", "0.0.0.0:5353", "—", "—", 20, 5353, 0)
        };

        int events = 0;
        target.CollectionChanged += (_, _) => events++;

        True(NetworkPortListSync.Apply(target, desired, names, byKey, desiredKeys),
            "first frame changes");
        Equal(2, target.Count, "two rows inserted");
        EqualText("chrome.exe", target[0].ProcessName, "process name resolved");
        EqualText("Unknown", target[1].ProcessName, "missing process name is unknown");

        events = 0;
        True(!NetworkPortListSync.Apply(target, desired, names, byKey, desiredKeys),
            "second frame is unchanged");
        Equal(0, events, "no CollectionChanged when data is unchanged");
    }

    private static void NetworkPortDiffStateOnly()
    {
        var target = new ObservableCollection<NetworkPortRowViewModel>();
        var byKey = new Dictionary<PortKey, NetworkPortRowViewModel>();
        var desiredKeys = new HashSet<PortKey>();
        var names = new Dictionary<uint, string> { [10] = "chrome.exe" };

        PortEntry[] listening =
        {
            PortEntryOf("TCP4", "127.0.0.1:443", "10.0.0.1:5000", "LISTEN", 10, 443, 5000)
        };
        PortEntry[] established =
        {
            PortEntryOf("TCP4", "127.0.0.1:443", "10.0.0.1:5000", "ESTABLISHED", 10, 443, 5000)
        };

        NetworkPortListSync.Apply(target, listening, names, byKey, desiredKeys);

        int events = 0;
        target.CollectionChanged += (_, _) => events++;

        True(!NetworkPortListSync.Apply(target, established, names, byKey, desiredKeys),
            "state change is not structural");
        Equal(0, events, "state update does not raise CollectionChanged");
        EqualText("ESTABLISHED", target[0].State, "state updated in place");
    }

    private static void NetworkPortDiffInsertRemove()
    {
        var target = new ObservableCollection<NetworkPortRowViewModel>();
        var byKey = new Dictionary<PortKey, NetworkPortRowViewModel>();
        var desiredKeys = new HashSet<PortKey>();
        var names = new Dictionary<uint, string>();

        PortEntry[] first =
        {
            PortEntryOf("TCP4", "0.0.0.0:80", "1.1.1.1:1000", "ESTABLISHED", 1, 80, 1000),
            PortEntryOf("TCP4", "0.0.0.0:81", "1.1.1.1:1001", "ESTABLISHED", 2, 81, 1001)
        };
        PortEntry[] second =
        {
            PortEntryOf("TCP4", "0.0.0.0:81", "1.1.1.1:1001", "ESTABLISHED", 2, 81, 1001),
            PortEntryOf("TCP4", "0.0.0.0:82", "1.1.1.1:1002", "ESTABLISHED", 3, 82, 1002)
        };

        NetworkPortListSync.Apply(target, first, names, byKey, desiredKeys);

        int events = 0;
        bool reset = false;
        target.CollectionChanged += (_, e) =>
        {
            events++;
            if (e.Action == NotifyCollectionChangedAction.Reset)
                reset = true;
        };

        True(NetworkPortListSync.Apply(target, second, names, byKey, desiredKeys),
            "insert/remove changes structure");
        Equal(2, target.Count, "two rows after churn");
        Equal(2, (int)target[0].Pid, "surviving row kept");
        Equal(3, (int)target[1].Pid, "new row inserted");
        True(events > 0, "collection notified");
        True(!reset, "no Reset redraw");
    }

    private static void NetworkPortDiffReorder()
    {
        var target = new ObservableCollection<NetworkPortRowViewModel>();
        var byKey = new Dictionary<PortKey, NetworkPortRowViewModel>();
        var desiredKeys = new HashSet<PortKey>();
        var names = new Dictionary<uint, string>();

        PortEntry[] first =
        {
            PortEntryOf("TCP4", "0.0.0.0:80", "1.1.1.1:1000", "ESTABLISHED", 1, 80, 1000),
            PortEntryOf("TCP4", "0.0.0.0:81", "1.1.1.1:1001", "ESTABLISHED", 2, 81, 1001),
            PortEntryOf("TCP4", "0.0.0.0:82", "1.1.1.1:1002", "ESTABLISHED", 3, 82, 1002)
        };
        PortEntry[] reordered = { first[2], first[0], first[1] };

        NetworkPortListSync.Apply(target, first, names, byKey, desiredKeys);

        int moves = 0;
        bool reset = false;
        target.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Move)
                moves++;
            if (e.Action == NotifyCollectionChangedAction.Reset)
                reset = true;
        };

        True(NetworkPortListSync.Apply(target, reordered, names, byKey, desiredKeys),
            "reorder changes structure");
        Equal(3, (int)target[0].Pid, "first row moved to front");
        Equal(1, (int)target[1].Pid, "second row follows");
        Equal(2, (int)target[2].Pid, "third row follows");
        Equal(1, moves, "one Move event");
        True(!reset, "reorder never resets");
    }

    private static void PortOwnerIdentityResolvesMatchingCreateTime()
    {
        PortEntry[] entries = { PortEntryOf("TCP4", "0.0.0.0:80", "1.1.1.1:1000", "ESTABLISHED", 10, 80, 1000) };
        var known = new Dictionary<uint, ProcessIdentitySample> { [10] = new(500, "chrome.exe") };

        Dictionary<uint, string> resolved = PortOwnerIdentity.Resolve(
            entries, known, (uint pid, out long createTime) => { createTime = 500; return true; });

        Equal(1, resolved.Count, "resolved count");
        EqualText("chrome.exe", resolved[10], "resolved name");
    }

    private static void PortOwnerIdentityRejectsUnknownPid()
    {
        PortEntry[] entries = { PortEntryOf("TCP4", "0.0.0.0:80", "1.1.1.1:1000", "ESTABLISHED", 99, 80, 1000) };
        var known = new Dictionary<uint, ProcessIdentitySample>();

        Dictionary<uint, string> resolved = PortOwnerIdentity.Resolve(
            entries, known, (uint pid, out long createTime) => { createTime = 0; return true; });

        Equal(0, resolved.Count, "unknown pid not resolved, falls back to Unknown upstream");
    }

    private static void PortOwnerIdentityRejectsFailedQuery()
    {
        PortEntry[] entries = { PortEntryOf("TCP4", "0.0.0.0:80", "1.1.1.1:1000", "ESTABLISHED", 10, 80, 1000) };
        var known = new Dictionary<uint, ProcessIdentitySample> { [10] = new(500, "chrome.exe") };

        // 模拟进程已退出：OpenProcess/GetProcessTimes 失败。
        Dictionary<uint, string> resolved = PortOwnerIdentity.Resolve(
            entries, known, (uint pid, out long createTime) => { createTime = 0; return false; });

        Equal(0, resolved.Count, "failed live query is not resolved");
    }

    private static void PortOwnerIdentityRejectsReusedPid()
    {
        PortEntry[] entries = { PortEntryOf("TCP4", "0.0.0.0:80", "1.1.1.1:1000", "ESTABLISHED", 10, 80, 1000) };
        var known = new Dictionary<uint, ProcessIdentitySample> { [10] = new(500, "chrome.exe") };

        // 当前存活进程的创建时间和快照里缓存的不一致：PID 已被复用，不能把旧名字安过去。
        Dictionary<uint, string> resolved = PortOwnerIdentity.Resolve(
            entries, known, (uint pid, out long createTime) => { createTime = 999; return true; });

        Equal(0, resolved.Count, "reused pid is not resolved");
    }

    private static void PortOwnerIdentityExcludesSystemPids()
    {
        PortEntry[] entries =
        {
            PortEntryOf("TCP4", "0.0.0.0:80", "1.1.1.1:1000", "ESTABLISHED", 0, 80, 1000),
            PortEntryOf("TCP4", "0.0.0.0:81", "1.1.1.1:1001", "ESTABLISHED", 4, 81, 1001)
        };
        var known = new Dictionary<uint, ProcessIdentitySample>
        {
            [0] = new(1, "Idle"),
            [4] = new(1, "System")
        };

        int queries = 0;
        Dictionary<uint, string> resolved = PortOwnerIdentity.Resolve(
            entries, known, (uint pid, out long createTime) => { queries++; createTime = 1; return true; });

        Equal(0, resolved.Count, "system pids excluded from resolution");
        Equal(0, queries, "system pids never trigger a live query");
    }

    private static void PortOwnerIdentityQueriesEachDistinctPidOnce()
    {
        // 同一 owner PID 出现在三条端口行里：去重后应该只查询一次。
        PortEntry[] entries =
        {
            PortEntryOf("TCP4", "0.0.0.0:80", "1.1.1.1:1000", "ESTABLISHED", 10, 80, 1000),
            PortEntryOf("TCP4", "0.0.0.0:81", "1.1.1.1:1001", "ESTABLISHED", 10, 81, 1001),
            PortEntryOf("UDP4", "0.0.0.0:82", "—", "—", 10, 82, 0)
        };
        var known = new Dictionary<uint, ProcessIdentitySample> { [10] = new(500, "chrome.exe") };

        var queriedPids = new List<uint>();
        Dictionary<uint, string> resolved = PortOwnerIdentity.Resolve(
            entries, known, (uint pid, out long createTime) =>
            {
                queriedPids.Add(pid);
                createTime = 500;
                return true;
            });

        Equal(1, resolved.Count, "one resolved entry for the repeated pid");
        Equal(1, queriedPids.Count, "distinct pid queried exactly once despite three rows");
    }

    private static void PortSortUsesNumericPort()
    {
        var vm = new NetworkViewModel(
            Dispatcher.CurrentDispatcher,
            static () => new Dictionary<uint, ProcessIdentitySample>(),
            static (uint pid, out long createTime) => { createTime = 0; return false; });

        try
        {
            PortEntry[] entries =
            {
                PortEntryOf("TCP4", "127.0.0.1:10000", "1.1.1.1:9000", "LISTEN", 1, 10000, 9000),
                PortEntryOf("TCP4", "127.0.0.1:80", "1.1.1.1:443", "LISTEN", 2, 80, 443),
                PortEntryOf("TCP4", "127.0.0.1:443", "1.1.1.1:10000", "LISTEN", 3, 443, 10000)
            };
            foreach (PortEntry entry in entries)
                vm.Rows.Add(new NetworkPortRowViewModel(entry, "p"));

            vm.ApplySort(nameof(NetworkPortRowViewModel.LocalPort), ListSortDirection.Ascending);
            int[] localAscending = vm.View.Cast<NetworkPortRowViewModel>().Select(r => (int)r.LocalPort).ToArray();
            True(localAscending.SequenceEqual(new[] { 80, 443, 10000 }), "local ports sort numerically ascending");

            vm.ToggleSort(nameof(NetworkPortRowViewModel.LocalPort));
            int[] localDescending = vm.View.Cast<NetworkPortRowViewModel>().Select(r => (int)r.LocalPort).ToArray();
            True(localDescending.SequenceEqual(new[] { 10000, 443, 80 }), "local ports toggle to numeric descending");

            vm.ApplySort(nameof(NetworkPortRowViewModel.RemotePort), ListSortDirection.Ascending);
            int[] remoteAscending = vm.View.Cast<NetworkPortRowViewModel>().Select(r => (int)r.RemotePort).ToArray();
            True(remoteAscending.SequenceEqual(new[] { 443, 9000, 10000 }), "remote ports sort numerically ascending");
        }
        finally
        {
            vm.Dispose();
        }
    }

    private static void PortKnownProcessesMapUsesCreateTimeAndName()
    {
        var buffer = new ProcessSample[4];
        buffer[0] = new ProcessSample(10, 4, 500, 0, 0, 0, 0, 0, 0, 0, "chrome.exe");
        buffer[1] = new ProcessSample(20, 4, 900, 0, 0, 0, 0, 0, 0, 0, "svchost.exe");
        var snapshot = new ProcessSnapshot(buffer, 2, 1, 1, _ => { });

        Dictionary<uint, ProcessIdentitySample> map = PortOwnerIdentity.CaptureKnownProcesses(snapshot);
        snapshot.Release();

        Equal(2, map.Count, "identity map respects count not buffer length");
        Equal(500, (int)map[10].CreateTime, "create time captured");
        EqualText("chrome.exe", map[10].Name, "process name captured");
        Equal(900, (int)map[20].CreateTime, "second entry create time");
    }

    private static PortEntry PortEntryOf(
        string protocol,
        string local,
        string remote,
        string state,
        uint pid,
        ushort localPort,
        ushort remotePort) => new(
            protocol,
            local,
            remote,
            state,
            pid,
            localPort,
            remotePort);
}
