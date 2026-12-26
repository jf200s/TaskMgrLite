using System.Collections.Generic;
using System.ComponentModel;
using System.IO;

namespace TaskMgrLite.Core;

/// <summary>
/// 文件描述搜索：ProcessFilter 统一口径、树形 FilterDescriptions 零分配传递、
/// FileDescriptionCache 路径去重/负缓存/容量上限与防 PID 复用校验。
/// </summary>
public static partial class SelfTest
{
    private static void TreeFilterMatchesFileDescription()
    {
        // PID 10 是不匹配的父，20 的映像名不含 UU 但文件描述含 UU，21 是 20 的不匹配子进程。
        NodeRef[] nodes = Nodes((10, 0), (20, 10), (21, 20));
        var values = new[]
        {
            new NodeOrderValues("parent.exe", 0, 0, 0),
            new NodeOrderValues("GameViewer.exe", 0, 0, 0),
            new NodeOrderValues("helper.exe", 0, 0, 0)
        };
        var descriptions = new string?[] { null, "网易UU远程", null };

        var visibility = new TreeVisibility();
        var flattener = new TreeFlattener();
        visibility.Rebuild(
            flattener, nodes, nodes.Length, ProcessViewMode.Tree,
            SortState.Empty, values, "uu", descriptions);

        ExpectPids(new uint[] { 20 }, visibility.Desired, "description match promoted child as root");
        Equal(0, visibility.Desired[0].Depth, "matched node depth is zero");
        True(!visibility.Desired[0].HasChildren, "unmatched child does not leave expander");

        // 同一进程数组下平铺 FilterRow 用的 ProcessFilter 判定必须与树形选中集合一致。
        int flatMatches = 0;
        for (int i = 0; i < nodes.Length; i++)
        {
            if (ProcessFilter.Matches(values[i].Name, nodes[i].Key.Pid, descriptions[i], "uu"))
                flatMatches++;
        }
        Equal(flatMatches, visibility.Desired.Count, "tree and flat filter counts agree");

        // 描述数组短于节点数时越界安全；null 描述时退回映像名 / PID。
        visibility.Rebuild(
            flattener, nodes, nodes.Length, ProcessViewMode.Tree,
            SortState.Empty, values, "GameViewer", new string?[1]);
        ExpectPids(new uint[] { 20 }, visibility.Desired, "short description array safe");
    }

    private static void TreeFilterWithDescriptionsAllocatesNothing()
    {
        const int count = 300;
        var nodes = new NodeRef[count];
        var values = new NodeOrderValues[count];
        var descriptions = new string?[count];
        var collapsed = new HashSet<ProcKey>();

        for (int i = 0; i < count; i++)
        {
            nodes[i] = new NodeRef(new ProcKey((uint)(i + 1), 1000 + i), i == 0 ? 0u : (uint)((i - 1) / 3 + 1));
            values[i] = new NodeOrderValues($"proc{i}", i % 5, i * 3, (uint)i);
            descriptions[i] = i % 3 == 0 ? "网易UU远程" : null;
        }

        var flattener = new TreeFlattener();
        var parents = new HashSet<ProcKey>();
        var output = new List<FlatNode>(count);
        TreeOrderOptions options = new(
            new SortState("MemoryMb", ListSortDirection.Ascending),
            values, "UU", descriptions);

        for (int i = 0; i < 32; i++)
            flattener.Flatten(nodes, count, collapsed, output, parents, options);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++)
            flattener.Flatten(nodes, count, collapsed, output, parents, options);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        True(allocated == 0, $"filtered descriptions steady state allocated {allocated} bytes");
    }

    private static void FileDescriptionCacheDeduplicatesPaths()
    {
        var cache = new FileDescriptionCache(2);
        var createTimes = new Dictionary<uint, long> { [10] = 500, [11] = 600, [12] = 700, [13] = 800 };
        var paths = new Dictionary<uint, string?>
        {
            [10] = @"C:\tools\GameViewer.exe",
            [11] = @"C:\tools\GameViewer.exe",
            [12] = @"C:\tools\blank.exe",
            [13] = @"C:\tools\gone.exe"
        };
        TryGetProcessPath getPath = (ProcKey key, out long ct, out string? path) =>
        {
            ct = createTimes[key.Pid];
            path = paths[key.Pid];
            return true;
        };

        int reads = 0;
        string? Read(string path)
        {
            reads++;
            if (path.EndsWith("blank.exe")) return "   ";
            if (path.EndsWith("gone.exe")) throw new IOException("file deleted");
            return "网易UU远程";
        }

        EqualText("网易UU远程", cache.Resolve(new ProcKey(10, 500), getPath, Read) ?? string.Empty, "first resolve");
        EqualText("网易UU远程", cache.Resolve(new ProcKey(11, 600), getPath, Read) ?? string.Empty, "same path second pid");
        Equal(1, reads, "same image path reads version info only once");

        True(cache.Resolve(new ProcKey(12, 700), getPath, Read) is null, "whitespace description normalized to null");
        True(cache.Resolve(new ProcKey(12, 700), getPath, Read) is null, "cached null returned");
        Equal(2, reads, "blank description also cached as negative result");

        True(cache.Resolve(new ProcKey(13, 800), getPath, Read) is null, "reader exception swallowed as null");
        True(cache.Resolve(new ProcKey(13, 800), getPath, Read) is null, "failed read cached");
        Equal(3, reads, "failed read not retried on cache hit");

        // 容量 2 装满后再压入不同路径，LRU 不无限增长。
        TryGetProcessPath extraPath = (ProcKey key, out long ct, out string? path) =>
        {
            ct = 1; path = $@"C:\other\{key.Pid}.exe"; return true;
        };
        for (uint pid = 100; pid < 120; pid++)
            cache.Resolve(new ProcKey(pid, 1), extraPath, _ => "desc");

        True(cache.CachedPathCount <= 2, $"path cache exceeded bound: {cache.CachedPathCount}");
    }

    private static void FileDescriptionCacheGuardsIdentityAndAccess()
    {
        var cache = new FileDescriptionCache(8);
        int reads = 0;
        string Read(string _) { reads++; return "描述"; }

        // 路径拒绝访问 / 进程已退出：不读版本资源。
        TryGetProcessPath denied = (ProcKey key, out long ct, out string? path) =>
        {
            ct = 0; path = null; return false;
        };
        True(cache.Resolve(new ProcKey(10, 500), denied, Read) is null, "access denied returns null");
        Equal(0, reads, "access denied never invokes description reader");

        // 查到句柄时 PID 已被复用：创建时间不一致，绝不把新进程描述挂到旧 key 上。
        TryGetProcessPath reused = (ProcKey key, out long ct, out string? path) =>
        {
            ct = 999; path = @"C:\new.exe"; return true;
        };
        True(cache.Resolve(new ProcKey(10, 500), reused, Read) is null, "reused pid rejected");
        Equal(0, reads, "reused pid never invokes description reader");

        // CreateTime 为 0 表示快照未提供，沿用全项目约定跳过比较。
        TryGetProcessPath live = (ProcKey key, out long ct, out string? path) =>
        {
            ct = 123; path = @"C:\same.exe"; return true;
        };
        EqualText("描述", cache.Resolve(new ProcKey(10, 0), live, Read) ?? string.Empty, "zero key create time allowed");
        EqualText("描述", cache.Resolve(new ProcKey(10, 123), live, Read) ?? string.Empty, "matching create time allowed");
    }

    private static void FileDescriptionNativeReadsOwnProcessPath()
    {
        uint self = (uint)Environment.ProcessId;
        True(ProcessIdentity.TryGetLiveCreateTime(self, out long ct), "own create time readable");
        True(FileDescriptionReader.TryGetPath(new ProcKey(self, ct), out long readCt, out string? path),
            "own path readable via limited query");
        True(readCt == ct, "native path query returns matching create time");
        True(!string.IsNullOrWhiteSpace(path), "own path non-empty");
        _ = FileDescriptionReader.ReadVersionDescription(path!);
    }
}
