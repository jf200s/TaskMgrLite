using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using TaskMgrLite.ViewModels;

namespace TaskMgrLite.Core;


/// <summary>
/// 不可变快照、采集线程释放、越界解析、结束进程身份校验与报告。
/// </summary>
public static partial class SelfTest
{
    private static void KillGuardsBlockSystemAndSelf()
    {
        uint selfPid = (uint)Environment.ProcessId;

        Equal((int)KillStatus.SystemProcess,
            (int)ProcessTerminator.Kill(new ProcKey(0, 1), selfPid).Status, "idle blocked");
        Equal((int)KillStatus.SystemProcess,
            (int)ProcessTerminator.Kill(new ProcKey(4, 1), selfPid).Status, "system blocked");
        Equal((int)KillStatus.SelfProcess,
            (int)ProcessTerminator.Kill(new ProcKey(selfPid, 1), selfPid).Status, "self blocked");
    }

    private static void KillErrorClassification()
    {
        Equal((int)KillStatus.AccessDenied,
            (int)ProcessTerminator.ClassifyWin32Error(5), "access denied");
        Equal((int)KillStatus.AlreadyExited,
            (int)ProcessTerminator.ClassifyWin32Error(87), "invalid parameter");
        Equal((int)KillStatus.AlreadyExited,
            (int)ProcessTerminator.ClassifyWin32Error(1168), "not found");
        Equal((int)KillStatus.Failed,
            (int)ProcessTerminator.ClassifyWin32Error(12345), "unknown error");
    }

    private static void KillReportSummarizesFailures()
    {
        var report = new KillReport(new[]
        {
            new KillOutcome(new ProcKey(10, 1), KillStatus.Success, 0),
            new KillOutcome(new ProcKey(11, 1), KillStatus.AccessDenied, 5)
        });

        Equal(1, report.Succeeded, "report success");
        Equal(1, report.Failed, "report failure");
        True(report.HasAccessDenied, "report access denied");

        string summary = report.BuildSummary("结束进程");
        True(summary.Contains("失败 1", StringComparison.Ordinal), "summary failure count");

        string message = report.BuildMessage("结束进程");
        True(message.Contains("成功 1", StringComparison.Ordinal), "message success count");
        True(message.Contains("拒绝访问", StringComparison.Ordinal), "message reason");
        True(message.Contains("PID 11", StringComparison.Ordinal), "message pid");
    }

    private static void CollectorDisposeGuard()
    {
        bool disposed = false;

        // Simulate Join(2000) timing out: worker still alive.
        True(!ProcessCollector.SafeDispose(false, () => disposed = true), "worker alive must not dispose");
        True(!disposed, "dispose action must not run");

        // Worker exited: resources may be released once.
        True(ProcessCollector.SafeDispose(true, () => disposed = true), "worker exited may dispose");
        True(disposed, "dispose action must run");
    }

    private static void CommandLineBufferGrow()
    {
        IntPtr buffer = new(12345);
        int capacity = 123;
        bool released = false;

        // Simulate OOM in AllocHGlobal: old pointer and capacity must survive.
        bool threw = false;
        try
        {
            CommandLineReader.GrowBuffer(
                ref buffer,
                ref capacity,
                8192,
                _ => throw new OutOfMemoryException(),
                _ => released = true);
        }
        catch (OutOfMemoryException)
        {
            threw = true;
        }

        True(threw, "OOM should propagate");
        True(buffer == new IntPtr(12345), "old buffer must not change");
        Equal(123, capacity, "old capacity must not change");
        True(!released, "old buffer must not be released on failed alloc");

        // Success path: allocate new, then release old.
        IntPtr grown = new(67890);
        IntPtr releasedPointer = IntPtr.Zero;
        bool releasedAfterAlloc = false;

        CommandLineReader.GrowBuffer(
            ref buffer,
            ref capacity,
            5000,
            _ => { releasedAfterAlloc = !released; return grown; },
            pointer => releasedPointer = pointer);

        True(buffer == grown, "buffer should be replaced");
        Equal(5000, capacity, "capacity should grow");
        True(releasedAfterAlloc, "release must happen after successful alloc");
        True(releasedPointer == new IntPtr(12345), "old pointer should be released");
    }

    private static void SnapshotSlotOwnership()
    {
        int released = 0;
        ProcessSnapshot Make() => new(
            new ProcessSample[1], 0, 0, 0,
            _ => released++);

        var slot = new SnapshotSlot();
        ProcessSnapshot first = Make();
        ProcessSnapshot second = Make();

        slot.Publish(first);
        slot.Publish(second);
        Equal(1, released, "publish releases old snapshot");

        ProcessSnapshot? taken = slot.Take();
        True(ReferenceEquals(taken, second), "take returns latest");
        True(slot.Take() is null, "slot empty after take");

        taken!.Release();
        Equal(2, released, "ui releases taken snapshot");
        taken.Release();
        Equal(2, released, "release is idempotent");

        ProcessSnapshot third = Make();
        slot.Publish(third);
        slot.Discard();
        Equal(3, released, "discard releases latest");
        slot.Discard();
        Equal(3, released, "second discard is a no-op");
        True(slot.Take() is null, "discard clears slot");
    }

    private static void FailedSampleKeepsLastSnapshot()
    {
        int released = 0;
        ProcessSnapshot Make(long seq) => new(
            new ProcessSample[1], 1, seq, seq,
            _ => released++);

        var slot = new SnapshotSlot();
        ProcessSnapshot first = Make(1);

        True(ProcessCollector.TryPublishSnapshot(slot, first), "first frame published");
        True(!ProcessCollector.TryPublishSnapshot(slot, null), "failed frame rejected");
        ProcessSnapshot? taken = slot.Take();
        True(ReferenceEquals(taken, first), "failed frame did not replace slot snapshot");
        Equal(0, released, "failed frame did not release retained snapshot");
        taken!.Release();

        ProcessSnapshot second = Make(2);
        slot.Publish(second);
        True(!ProcessCollector.TryPublishSnapshot(slot, null), "failed frame rejected with occupied slot");
        True(ReferenceEquals(slot.Take(), second), "occupied slot still returns good snapshot");
        second.Release();
        Equal(2, released, "each snapshot released once");
    }

    private static void MetricsSessionStopsWithoutBlockingCaller()
    {
        var entered = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        int disposed = 0;
        int published = 0;

        var session = new MetricsSession(
            () =>
            {
                entered.Set();
                release.Wait(5000);
                return default;
            },
            _ => Interlocked.Increment(ref published),
            () => Interlocked.Increment(ref disposed),
            tickMs: 10);

        try
        {
            session.Start();
            True(entered.Wait(2000), "worker entered blocking sample");

            var clock = System.Diagnostics.Stopwatch.StartNew();
            session.Stop();
            long stopMs = clock.ElapsedMilliseconds;

            True(stopMs < 200, $"Stop() blocked caller for {stopMs}ms");
            Equal(0, Volatile.Read(ref disposed), "resources not disposed while worker still blocked");
            release.Set();

            True(SpinWait.SpinUntil(() => Volatile.Read(ref disposed) == 1, 3000),
                "resources disposed after worker exits");
            Equal(0, Volatile.Read(ref published), "result finishing after Stop is not published");

            session.Stop();
            Thread.Sleep(50);
            Equal(1, Volatile.Read(ref disposed), "Stop is idempotent");
        }
        finally
        {
            release.Set();
            entered.Dispose();
            release.Dispose();
        }
    }

    private static void ApplySnapshotReplacesDeadRowsWithoutReset()
    {
        const int total = 537;
        const int churn = 33;

        var vm = new MainViewModel(useRealData: false, stats: false, probeExit: false);
        try
        {
            int resets = 0;
            vm.Rows.CollectionChanged += (_, e) =>
            {
                if (e.Action == NotifyCollectionChangedAction.Reset) resets++;
            };

            var first = new ProcessSample[total];
            for (int i = 0; i < total; i++)
                first[i] = SampleForTable((uint)(i + 1), 0, 100, $"proc-{i:D3}.exe");

            vm.ApplySnapshotForTest(first, total);
            Equal(total, vm.Rows.Count, "first frame rows");
            Equal(1, resets, "first frame resets once from empty");

            // 高负载实测量级：33 个退出 + 33 个新建，总数不变。
            // 旧实现先在 ApplySnapshot 里 Rows.Remove 33 行，Rows.Count 降为 504，
            // 与 537 的差值 33 > bulkThreshold(32) 触发整表 Reset。
            var next = new ProcessSample[total];
            int n = 0;
            for (int i = 0; i < total - churn; i++)
                next[n++] = SampleForTable((uint)(i + 1), 0, 100, $"proc-{i:D3}.exe");
            for (int i = 0; i < churn; i++)
                next[n++] = SampleForTable((uint)(2000 + i), 0, 100, $"new-{i:D2}.exe");

            vm.ApplySnapshotForTest(next, total);

            Equal(1, resets, "dead rows replaced incrementally without reset");
            Equal(total, vm.Rows.Count, "rows after churn");

            var keys = new HashSet<ProcKey>();
            foreach (ProcessRowViewModel row in vm.Rows)
                keys.Add(row.KeyStruct);

            True(keys.Contains(new ProcKey(2000, 100)), "new row present");
            True(!keys.Contains(new ProcKey(total, 100)), "dead row removed from Rows");
        }
        finally
        {
            vm.Dispose();
        }
    }

    private static void ParseIntoBounds()
    {
        const int header = ProcessEnumerator.HeaderSize;
        const int secondOffset = header;
        const int namesOffset = header * 2;
        const int writtenLength = namesOffset + 8;
        const int capacity = header * 4;

        IntPtr buffer = Marshal.AllocHGlobal(capacity);

        try
        {
            Marshal.Copy(new byte[capacity], 0, buffer, capacity);

            // 两条记录链：0 -> header -> 结束；名称放在两条固定头之后。
            Marshal.WriteInt32(buffer, 0x00, header);       // NextEntryOffset 0x100（8 字节对齐）
            Marshal.WriteInt32(buffer, 0x04, 3);
            Marshal.WriteInt64(buffer, 0x20, 222);
            Marshal.WriteInt16(buffer, 0x38, 4);
            Marshal.WriteIntPtr(buffer, 0x40, IntPtr.Add(buffer, namesOffset));
            Marshal.WriteIntPtr(buffer, 0x50, (IntPtr)123);
            Marshal.WriteIntPtr(buffer, 0x58, (IntPtr)4);
            Marshal.WriteInt32(buffer, 0x60, 77);

            IntPtr second = IntPtr.Add(buffer, secondOffset);
            Marshal.WriteInt32(second, 0x00, 0);
            Marshal.WriteInt32(second, 0x04, 1);
            Marshal.WriteInt64(second, 0x20, 333);
            Marshal.WriteInt16(second, 0x38, 2);
            Marshal.WriteIntPtr(second, 0x40, IntPtr.Add(buffer, namesOffset + 4));
            Marshal.WriteIntPtr(second, 0x50, (IntPtr)456);
            Marshal.WriteIntPtr(second, 0x58, (IntPtr)123);

            Marshal.WriteInt16(buffer, namesOffset, (short)'a');
            Marshal.WriteInt16(buffer, namesOffset + 2, (short)'b');
            Marshal.WriteInt16(buffer, namesOffset + 4, (short)'c');

            var entries = new RawProcessEntry[0];
            True(ProcessEnumerator.TryParseInto(buffer, writtenLength, ref entries, out int count), "valid chain accepted");
            Equal(2, count, "valid entry count");
            Equal(123, (int)entries[0].Pid, "parsed pid");
            Equal(456, (int)entries[1].Pid, "second parsed pid");
            Equal(4, entries[0].NameByteLength, "parsed name length");
            True(entries[0].NamePointer == IntPtr.Add(buffer, namesOffset), "parsed name pointer");

            // writtenLength 是内核实际写入字节数：名称虽然在分配容量内，但在 writtenLength 外也必须拒绝。
            True(!ProcessEnumerator.TryParseInto(buffer, namesOffset, ref entries, out int outCount),
                "name beyond writtenLength rejected");
            Equal(0, outCount, "failed parse reports zero count");

            True(!ProcessEnumerator.TryParseInto(buffer, header - 1, ref entries, out _), "truncated header rejected");

            // 奇数名称字节数不是合法 UTF-16。
            Marshal.WriteInt16(buffer, 0x38, 3);
            True(!ProcessEnumerator.TryParseInto(buffer, writtenLength, ref entries, out _), "odd name length rejected");
            Marshal.WriteInt16(buffer, 0x38, 4);

            // 名称指针越过 writtenLength 时整帧判失败。
            Marshal.WriteIntPtr(buffer, 0x40, IntPtr.Add(buffer, writtenLength));
            True(!ProcessEnumerator.TryParseInto(buffer, writtenLength, ref entries, out _), "out-of-range name pointer rejected");
            Marshal.WriteIntPtr(buffer, 0x40, IntPtr.Add(buffer, namesOffset));

            // 非 8 字节对齐的 nextOffset（0x104）和指向固定头内部的 nextOffset（0x10）都整帧拒绝。
            Marshal.WriteInt32(buffer, 0x00, header + 4);
            True(!ProcessEnumerator.TryParseInto(buffer, writtenLength, ref entries, out _), "unaligned next offset rejected");
            Marshal.WriteInt32(buffer, 0x00, 0x10);
            True(!ProcessEnumerator.TryParseInto(buffer, writtenLength, ref entries, out _), "short next offset rejected");

            // nextOffset 指向 writtenLength 之后也不能按部分成功返回。
            Marshal.WriteInt32(buffer, 0x00, header * 4);
            True(!ProcessEnumerator.TryParseInto(buffer, writtenLength, ref entries, out _), "next offset beyond writtenLength rejected");
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
