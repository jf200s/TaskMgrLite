using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using TaskMgrLite.Interop;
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

    private static void PortOwnerIdentityResolvesCurrentIdentity()
    {
        PortEntry[] entries =
        {
            PortEntryOf("TCP4", "0.0.0.0:80", "1.1.1.1:1000", "ESTABLISHED", 10, 80, 1000),
            PortEntryOf("UDP4", "0.0.0.0:5353", "—", "—", 10, 5353, 0),
            PortEntryOf("TCP4", "0.0.0.0:81", "1.1.1.1:1001", "ESTABLISHED", 11, 81, 1001)
        };

        var queried = new List<uint>();
        var cache = new PortOwnerIdentityCache();
        Dictionary<uint, string> resolved = PortOwnerIdentity.ResolveCurrent(
            entries,
            cache,
            (uint pid, out long createTime) =>
            {
                createTime = pid == 10 ? 500 : 600;
                return true;
            },
            (uint pid, out ProcessIdentitySample identity) =>
            {
                queried.Add(pid);
                identity = new ProcessIdentitySample(
                    pid == 10 ? 500 : 600,
                    pid == 10 ? "new.exe" : "other.exe");
                return true;
            },
            out int distinctOwners,
            out int createTimeQueries,
            out int identityQueries,
            out int cacheHits);

        Equal(2, distinctOwners, "system pids excluded from owner count");
        Equal(2, createTimeQueries, "each distinct current owner create time is queried once");
        Equal(2, identityQueries, "initial owner identities are queried once");
        Equal(0, cacheHits, "initial owner identity cache has no hits");
        Equal(2, queried.Count, "two owner identities queried");
        EqualText("new.exe", resolved[10], "current identity name resolved");
        EqualText("other.exe", resolved[11], "second current identity name resolved");
    }

    private static void PortOwnerIdentityCacheReusesStableIdentity()
    {
        PortEntry[] entries =
        {
            PortEntryOf("TCP4", "0.0.0.0:80", "1.1.1.1:1000", "ESTABLISHED", 10, 80, 1000)
        };
        var cache = new PortOwnerIdentityCache(2);
        int createQueries = 0;
        int identityQueries = 0;

        Dictionary<uint, string> First() => PortOwnerIdentity.ResolveCurrent(
            entries,
            cache,
            (uint _, out long createTime) =>
            {
                createQueries++;
                createTime = 500;
                return true;
            },
            (uint _, out ProcessIdentitySample identity) =>
            {
                identityQueries++;
                identity = new(500, "stable.exe");
                return true;
            },
            out _, out _, out _, out _);

        EqualText("stable.exe", First()[10], "first owner lookup resolves name");
        EqualText("stable.exe", First()[10], "stable owner cache reuses name");
        Equal(2, createQueries, "stable owner still verifies create time each frame");
        Equal(1, identityQueries, "stable owner reads path only once");
    }

    private static void PortOwnerIdentityCacheRefreshesOnReuse()
    {
        PortEntry[] entries =
        {
            PortEntryOf("TCP4", "0.0.0.0:80", "1.1.1.1:1000", "ESTABLISHED", 10, 80, 1000)
        };
        var cache = new PortOwnerIdentityCache(2);
        long createTime = 500;
        int identityQueries = 0;

        Dictionary<uint, string> Resolve() => PortOwnerIdentity.ResolveCurrent(
            entries,
            cache,
            (uint _, out long current) => { current = createTime; return true; },
            (uint _, out ProcessIdentitySample identity) =>
            {
                identityQueries++;
                identity = new(createTime, createTime == 500 ? "old.exe" : "new.exe");
                return true;
            },
            out _, out _, out _, out _);

        EqualText("old.exe", Resolve()[10], "original identity resolves");
        createTime = 900;
        EqualText("new.exe", Resolve()[10], "pid reuse refreshes identity");
        Equal(2, identityQueries, "pid reuse reads the new path once");
        Equal(1, cache.Count, "pid reuse leaves one bounded cache entry");
    }

    private static void PortOwnerIdentityCacheDropsExitedIdentity()
    {
        PortEntry[] entries =
        {
            PortEntryOf("TCP4", "0.0.0.0:80", "1.1.1.1:1000", "ESTABLISHED", 10, 80, 1000)
        };
        var cache = new PortOwnerIdentityCache(2);
        bool alive = true;

        Dictionary<uint, string> Resolve() => PortOwnerIdentity.ResolveCurrent(
            entries,
            cache,
            (uint _, out long current) => { current = 500; return alive; },
            (uint _, out ProcessIdentitySample identity) =>
            {
                identity = new(500, "stale.exe");
                return true;
            },
            out _, out _, out _, out _);

        EqualText("stale.exe", Resolve()[10], "identity is initially cached");
        alive = false;
        Dictionary<uint, string> afterExit = Resolve();
        Equal(0, afterExit.Count, "exited owner is not resolved from stale cache");
        Equal(0, cache.Count, "exited owner is removed from cache");
    }

    private static void PortSortUsesNumericPort()
    {
        var vm = new NetworkViewModel(
            Dispatcher.CurrentDispatcher,
            static (uint pid, out long createTime) =>
            {
                createTime = 0;
                return false;
            },
            static (uint pid, out ProcessIdentitySample identity) =>
            {
                identity = default;
                return false;
            });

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

    private static void PortReaderParsesSyntheticRows()
    {
        byte[] tcp4 = new byte[4 + 24];
        WriteCount(tcp4, 1);
        WriteUInt32(tcp4, 4, 5);
        WriteAddress(tcp4, 8, 127, 0, 0, 1);
        WritePort(tcp4, 12, 8080);
        WriteAddress(tcp4, 16, 10, 0, 0, 2);
        WritePort(tcp4, 20, 443);
        WriteUInt32(tcp4, 24, 1234);

        PortQueryResult tcp4Result = PortReader.ParseForDiagnostics(tcp4, true, PortNative.AfInet);
        Equal((int)PortQueryStatus.Ok, (int)tcp4Result.Status, "TCP4 synthetic table accepted");
        Equal(1, tcp4Result.Entries.Length, "TCP4 row count");
        EqualText("127.0.0.1:8080", tcp4Result.Entries[0].LocalEndpoint, "TCP4 local endpoint");
        EqualText("10.0.0.2:443", tcp4Result.Entries[0].RemoteEndpoint, "TCP4 remote endpoint");
        Equal(1234, (int)tcp4Result.Entries[0].Pid, "TCP4 owner PID");

        byte[] tcp6 = new byte[4 + 56];
        WriteCount(tcp6, 1);
        WriteAddress(tcp6, 4, IPAddress.Parse("2001:db8::1").GetAddressBytes());
        WritePort(tcp6, 24, 8443);
        WriteAddress(tcp6, 28, IPAddress.Parse("2001:db8::2").GetAddressBytes());
        WritePort(tcp6, 48, 443);
        WriteUInt32(tcp6, 52, 5);
        WriteUInt32(tcp6, 56, 4321);

        PortQueryResult tcp6Result = PortReader.ParseForDiagnostics(tcp6, true, PortNative.AfInet6);
        Equal((int)PortQueryStatus.Ok, (int)tcp6Result.Status, "TCP6 synthetic table accepted");
        EqualText("[2001:db8::1]:8443", tcp6Result.Entries[0].LocalEndpoint, "TCP6 local endpoint");
        EqualText("[2001:db8::2]:443", tcp6Result.Entries[0].RemoteEndpoint, "TCP6 remote endpoint");
        Equal(4321, (int)tcp6Result.Entries[0].Pid, "TCP6 owner PID");

        byte[] udp4 = new byte[4 + 12];
        WriteCount(udp4, 1);
        WriteAddress(udp4, 4, 0, 0, 0, 0);
        WritePort(udp4, 8, 5353);
        WriteUInt32(udp4, 12, 5678);

        PortQueryResult udp4Result = PortReader.ParseForDiagnostics(udp4, false, PortNative.AfInet);
        Equal((int)PortQueryStatus.Ok, (int)udp4Result.Status, "UDP4 synthetic table accepted");
        EqualText("0.0.0.0:5353", udp4Result.Entries[0].LocalEndpoint, "UDP4 local endpoint");
        Equal(5678, (int)udp4Result.Entries[0].Pid, "UDP4 owner PID");

        byte[] udp6 = new byte[4 + 28];
        WriteCount(udp6, 1);
        WriteAddress(udp6, 4, IPAddress.Parse("::1").GetAddressBytes());
        WritePort(udp6, 24, 5353);
        WriteUInt32(udp6, 28, 6789);

        PortQueryResult udp6Result = PortReader.ParseForDiagnostics(udp6, false, PortNative.AfInet6);
        Equal((int)PortQueryStatus.Ok, (int)udp6Result.Status, "UDP6 synthetic table accepted");
        EqualText("[::1]:5353", udp6Result.Entries[0].LocalEndpoint, "UDP6 local endpoint");
        Equal(6789, (int)udp6Result.Entries[0].Pid, "UDP6 owner PID");
    }

    private static void PortReaderRejectsSyntheticTruncation()
    {
        byte[] truncated = new byte[4 + 24];
        WriteCount(truncated, 2);

        PortQueryResult result = PortReader.ParseForDiagnostics(truncated, true, PortNative.AfInet);
        Equal((int)PortQueryStatus.Error, (int)result.Status, "truncated table rejected");
        Equal(0, result.Entries.Length, "truncated table returns no partial rows");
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

    private static void WriteCount(byte[] buffer, uint count) => WriteUInt32(buffer, 0, count);

    private static void WriteUInt32(byte[] buffer, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(offset, sizeof(uint)), value);

    private static void WritePort(byte[] buffer, int offset, ushort port)
    {
        ushort networkOrder = (ushort)((port << 8) | (port >> 8));
        WriteUInt32(buffer, offset, networkOrder);
    }

    private static void WriteAddress(byte[] buffer, int offset, params byte[] address) =>
        address.CopyTo(buffer, offset);
}
