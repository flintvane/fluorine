using System;
using System.Runtime.CompilerServices;
using Xunit;

namespace Fluorine;

/// <summary>
/// Dependency reconfiguration: switching, sliding and growing reads, nested runs,
/// exceptions and dispose. Steady-state allocation is measured on the scheduler thread.
/// </summary>
public class ReconfigAllocTests : AcceptanceTest
{
    [Fact(DisplayName = "C1 A switch keeps only the selector and the alternative just read")]
    public void SwitchTracksOnlyTheCurrentAlternative()
    {
        var scheduler = new ManualScheduler();
        try
        {
            const int alternatives = 8;
            var selector = new Register<int>(0);
            var alts = new Register<int>[alternatives];
            for (int i = 0; i < alternatives; i++)
                alts[i] = new Register<int>(100 + i);

            int runs = 0;
            int seen = -1;
            new Reactor(scheduler).Add(() =>
            {
                runs++;
                int index = selector.Value % alternatives;
                seen = alts[index].Value;
            });
            scheduler.Pump();
            Assert.Equal(1, runs);
            Assert.Equal(100, seen);

            selector.Value = 1;
            scheduler.Pump();
            Assert.Equal(2, runs);
            Assert.Equal(101, seen);

            alts[0].Value = 999;
            scheduler.Pump();
            Assert.Equal(2, runs);

            alts[3].Value = 303;
            scheduler.Pump();
            Assert.Equal(2, runs);

            alts[1].Value = 201;
            scheduler.Pump();
            Assert.Equal(3, runs);
            Assert.Equal(201, seen);

            selector.Value = 3;
            scheduler.Pump();
            Assert.Equal(4, runs);
            Assert.Equal(303, seen);

            alts[1].Value = 202;
            scheduler.Pump();
            Assert.Equal(4, runs);

            alts[3].Value = 304;
            scheduler.Pump();
            Assert.Equal(5, runs);
            Assert.Equal(304, seen);

            // One stale dependency per switch: the scratch list is never touched.
            Assert.Null(scheduler.StaleRegisterScratch);

#if NETCOREAPP
            for (int i = 0; i < 32; i++)
            {
                selector.Value = i;
                scheduler.Pump();
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 40; i++)
            {
                selector.Value = 1_000 + i;
                scheduler.Pump();
            }

            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
            Assert.Null(scheduler.StaleRegisterScratch);
#endif
        }
        finally
        {
            scheduler.Shutdown();
        }
    }

    [Fact(DisplayName = "C2 A sliding window drops the register that left and keeps the rest")]
    public void SlidingWindowDropsTheRegisterThatLeft()
    {
        var scheduler = new ManualScheduler();
        try
        {
            const int length = 32;
            const int width = 10;
            var cells = new Register<int>[length];
            for (int i = 0; i < length; i++)
                cells[i] = new Register<int>(i + 1);

            int start = 0;
            int runs = 0;
            long sum = 0;
            new Reactor(scheduler).Add(() =>
            {
                runs++;
                int origin = start;
                long total = 0;
                for (int i = 0; i < width; i++)
                    total += cells[(origin + i) % length].Value;
                sum = total;
            });
            scheduler.Pump();
            Assert.Equal(1, runs);
            Assert.Equal(ExpectedWindow(cells, 0, width), sum);

            int leaving = start;
            start = 1;
            cells[leaving].Value = 1_000;
            scheduler.Pump();
            Assert.Equal(2, runs);
            Assert.Equal(ExpectedWindow(cells, start, width), sum);

            cells[leaving].Value = 1_001;
            scheduler.Pump();
            Assert.Equal(2, runs);

            cells[11].Value = 77;
            scheduler.Pump();
            Assert.Equal(2, runs);

            cells[1].Value = 50;
            scheduler.Pump();
            Assert.Equal(3, runs);
            Assert.Equal(ExpectedWindow(cells, start, width), sum);

            cells[10].Value = 80;
            scheduler.Pump();
            Assert.Equal(4, runs);
            Assert.Equal(ExpectedWindow(cells, start, width), sum);

            Assert.Null(scheduler.StaleRegisterScratch);

#if NETCOREAPP
            int tick = 10_000;
            for (int n = 0; n < length * 2; n++)
            {
                int drop = start;
                start = (start + 1) % length;
                cells[drop].Value = ++tick;
                scheduler.Pump();
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int n = 0; n < 40; n++)
            {
                int drop = start;
                start = (start + 1) % length;
                cells[drop].Value = ++tick;
                scheduler.Pump();
            }

            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
            Assert.Null(scheduler.StaleRegisterScratch);
#endif
        }
        finally
        {
            scheduler.Shutdown();
        }
    }

    [Fact(DisplayName = "C3 Alternating one and eleven reads drops the extras on the narrow run")]
    public void AlternatingWidthDropsTheExtraReads()
    {
        var scheduler = new ManualScheduler();
        try
        {
            const int narrow = 1;
            const int wide = 11;
            var cells = new Register<int>[wide];
            for (int i = 0; i < wide; i++)
                cells[i] = new Register<int>(i + 1);

            int width = narrow;
            int runs = 0;
            long sum = 0;
            new Reactor(scheduler).Add(() =>
            {
                runs++;
                int n = width;
                long total = 0;
                for (int i = 0; i < n; i++)
                    total += cells[i].Value;
                sum = total;
            });
            scheduler.Pump();
            Assert.Equal(1, runs);
            Assert.Equal(cells[0].Value, (int)sum);

            width = wide;
            cells[0].Value = 100;
            scheduler.Pump();
            Assert.Equal(2, runs);
            Assert.Equal(ExpectedPrefix(cells, wide), sum);

            cells[7].Value = 70;
            scheduler.Pump();
            Assert.Equal(3, runs);

            width = narrow;
            cells[0].Value = 101;
            scheduler.Pump();
            Assert.Equal(4, runs);
            Assert.Equal(101L, sum);

            cells[7].Value = 71;
            cells[10].Value = 72;
            scheduler.Pump();
            Assert.Equal(4, runs);

            cells[0].Value = 102;
            scheduler.Pump();
            Assert.Equal(5, runs);
            Assert.Equal(102L, sum);

            var scratch = scheduler.StaleRegisterScratch;
            Assert.NotNull(scratch);
            Assert.Empty(scratch);

#if NETCOREAPP
            int tick = 1_000;
            for (int n = 0; n < 8; n++)
            {
                width = width == narrow ? wide : narrow;
                cells[0].Value = ++tick;
                scheduler.Pump();
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int n = 0; n < 40; n++)
            {
                width = width == narrow ? wide : narrow;
                cells[0].Value = ++tick;
                scheduler.Pump();
            }

            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
            Assert.NotNull(scheduler.StaleRegisterScratch);
            Assert.Empty(scheduler.StaleRegisterScratch);
#endif
        }
        finally
        {
            scheduler.Shutdown();
        }
    }

    [Fact(DisplayName = "A repeated read in one run does not hide another stale dependency")]
    public void DuplicateReadDoesNotSkipAStaleDependency()
    {
        var scheduler = new ManualScheduler();
        try
        {
            var a = new Register<int>(0);
            var b = new Register<int>(0);
            var c = new Register<int>(0);
            int runs = 0;
            bool readC = true;
            new Reactor(scheduler).Add(() =>
            {
                runs++;
                _ = a.Value;
                _ = a.Value;
                _ = b.Value;
                if (readC)
                    _ = c.Value;
            });
            scheduler.Pump();
            Assert.Equal(1, runs);

            readC = false;
            a.Value = 1;
            scheduler.Pump();
            Assert.Equal(2, runs);

            c.Value = 1;
            scheduler.Pump();
            Assert.Equal(2, runs);

            b.Value = 1;
            scheduler.Pump();
            Assert.Equal(3, runs);

            a.Value = 2;
            scheduler.Pump();
            Assert.Equal(4, runs);

            c.Value = 2;
            scheduler.Pump();
            Assert.Equal(4, runs);
        }
        finally
        {
            scheduler.Shutdown();
        }
    }

    [Fact(DisplayName = "A nested self run merges partial reads and drops what neither read")]
    public void NestedSelfRunMergesPartialReadsAndDropsStale()
    {
        var scheduler = new ManualScheduler();
        try
        {
            var keep = new Register<int>(0);
            var nestedOnly = new Register<int>(0);
            var afterOnly = new Register<int>(0);
            var stale = new Register<int>(0);
            int stage = 0;
            int runs = 0;
            Reaction reaction = null;
            reaction = new Reactor(scheduler).Add(() =>
            {
                runs++;
                if (stage == 0)
                {
                    _ = keep.Value;
                    _ = stale.Value;
                    return;
                }

                if (stage == 1)
                {
                    _ = keep.Value;
                    _ = keep.Value;
                    Reaction.Pause(() =>
                    {
                        stage = 2;
                        reaction.Execute();
                        stage = 3;
                    });
                    _ = afterOnly.Value;
                    return;
                }

                if (stage == 2)
                {
                    _ = nestedOnly.Value;
                    return;
                }

                _ = keep.Value;
                _ = nestedOnly.Value;
                _ = afterOnly.Value;
            });
            scheduler.Pump();
            Assert.Equal(1, runs);

            stage = 1;
            reaction.Execute();
            Assert.Equal(3, runs);

            stale.Value = 1;
            scheduler.Pump();
            Assert.Equal(3, runs);

            keep.Value = 1;
            scheduler.Pump();
            Assert.Equal(4, runs);

            nestedOnly.Value = 1;
            scheduler.Pump();
            Assert.Equal(5, runs);

            afterOnly.Value = 1;
            scheduler.Pump();
            Assert.Equal(6, runs);

            stale.Value = 2;
            scheduler.Pump();
            Assert.Equal(6, runs);
        }
        finally
        {
            scheduler.Shutdown();
        }
    }

    [Fact(DisplayName = "An inline run that is not a re-entry drops dependencies it did not read")]
    public void FreshInlineRunDropsDependenciesItDidNotRead()
    {
        var scheduler = new ManualScheduler();
        try
        {
            var a = new Register<int>(0);
            var b = new Register<int>(0);
            int runs = 0;
            bool wide = true;
            var reaction = new Reactor(scheduler).Add(() =>
            {
                runs++;
                _ = a.Value;
                _ = a.Value;
                if (wide)
                    _ = b.Value;
            });
            scheduler.Pump();
            Assert.Equal(1, runs);

            wide = false;
            reaction.Execute();
            Assert.Equal(2, runs);

            b.Value = 1;
            scheduler.Pump();
            Assert.Equal(2, runs);

            a.Value = 1;
            scheduler.Pump();
            Assert.Equal(3, runs);
            Assert.Equal(3, reaction.ExecutionCount);
        }
        finally
        {
            scheduler.Shutdown();
        }
    }

    [Fact(DisplayName = "A paused reaction executing another drops only that reaction's stale reads")]
    public void PausedOuterExecuteDropsOnlyTheInnerStaleReads()
    {
        var scheduler = new ManualScheduler();
        try
        {
            var o1 = new Register<int>(0);
            var o2 = new Register<int>(0);
            var o3 = new Register<int>(0);
            var i1 = new Register<int>(0);
            var i2 = new Register<int>(0);
            var i3 = new Register<int>(0);
            int outerRuns = 0;
            int innerRuns = 0;
            int outerPhase = 0;
            int innerPhase = 0;
            int scratchAfterInner = -2;
            var reactor = new Reactor(scheduler);
            var inner = reactor.Add(() =>
            {
                innerRuns++;
                _ = i1.Value;
                if (innerPhase == 0)
                {
                    _ = i2.Value;
                    _ = i3.Value;
                }
            });
            reactor.Add(() =>
            {
                outerRuns++;
                if (outerPhase == 0)
                {
                    _ = o1.Value;
                    _ = o2.Value;
                    _ = o3.Value;
                    return;
                }

                _ = o1.Value;
                if (outerPhase == 1)
                {
                    Reaction.Pause(() => inner.Execute());
                    var scratch = Scheduler.Current.StaleRegisterScratch;
                    scratchAfterInner = scratch == null ? -1 : scratch.Count;
                    outerPhase = 2;
                }
            });
            scheduler.Pump();
            Assert.Equal(1, outerRuns);
            Assert.Equal(1, innerRuns);

            outerPhase = 1;
            innerPhase = 1;
            o1.Value = 1;
            scheduler.Pump();
            Assert.Equal(2, outerRuns);
            Assert.Equal(2, innerRuns);
            Assert.Equal(0, scratchAfterInner);

            i2.Value = 1;
            i3.Value = 1;
            o2.Value = 1;
            o3.Value = 1;
            scheduler.Pump();
            Assert.Equal(2, outerRuns);
            Assert.Equal(2, innerRuns);

            i1.Value = 1;
            scheduler.Pump();
            Assert.Equal(3, innerRuns);
            Assert.Equal(2, outerRuns);

            o1.Value = 2;
            scheduler.Pump();
            Assert.Equal(3, outerRuns);
            Assert.Equal(3, innerRuns);

            Assert.NotNull(scheduler.StaleRegisterScratch);
            Assert.Empty(scheduler.StaleRegisterScratch);
        }
        finally
        {
            scheduler.Shutdown();
        }
    }

    [Fact(DisplayName = "An exception mid-run still unsubscribes dependencies not read yet")]
    public void ExceptionMidRunUnsubscribesUnreadDependencies()
    {
        var scheduler = new ManualScheduler();
        try
        {
            using var log = new Log();
            var a = new Register<int>(0);
            var b = new Register<int>(0);
            int runs = 0;
            bool boom = false;
            new Reactor(scheduler).Add(() =>
            {
                runs++;
                _ = a.Value;
                _ = a.Value;
                if (boom)
                    throw new InvalidOperationException("mid-run");
                _ = b.Value;
            });
            scheduler.Pump();
            Assert.Equal(1, runs);
            Assert.Empty(log.Snapshot());

            boom = true;
            a.Value = 1;
            scheduler.Pump();
            Assert.Equal(2, runs);
            var logged = Assert.Single(log.Snapshot());
            Assert.Equal("mid-run", logged.Message);

            b.Value = 1;
            scheduler.Pump();
            Assert.Equal(2, runs);

            boom = false;
            a.Value = 2;
            scheduler.Pump();
            Assert.Equal(3, runs);

            b.Value = 2;
            scheduler.Pump();
            Assert.Equal(4, runs);
        }
        finally
        {
            scheduler.Shutdown();
        }
    }

    [Fact(DisplayName = "Dispose detaches a reaction from every register it read")]
    public void DisposeDetachesEveryDependency()
    {
        var scheduler = new ManualScheduler();
        try
        {
            var regs = new Register<int>[4];
            for (int i = 0; i < regs.Length; i++)
                regs[i] = new Register<int>(i);

            int runs = 0;
            var reaction = new Reactor(scheduler).Add(() =>
            {
                runs++;
                for (int i = 0; i < regs.Length; i++)
                    _ = regs[i].Value;
            });
            scheduler.Pump();
            Assert.Equal(1, runs);

            reaction.Dispose();
            scheduler.Pump();
            Assert.Equal(1, runs);
            Assert.NotNull(scheduler.StaleRegisterScratch);
            Assert.Empty(scheduler.StaleRegisterScratch);
            foreach (var reg in regs)
                Assert.Empty(reg._listeners);

            foreach (var reg in regs)
                reg.Value++;
            scheduler.Pump();
            Assert.Equal(1, runs);
            Assert.Equal(2, reaction.ExecutionCount);
        }
        finally
        {
            scheduler.Shutdown();
        }
    }

    [Fact(DisplayName = "UnsubscribeStale(0) detaches with or without a current scheduler")]
    public void UnsubscribeStaleZeroDetachesWithOrWithoutScheduler()
    {
        var scheduler = new ManualScheduler();
        try
        {
            var one = new Register<int>(0);
            int oneRuns = 0;
            var single = new Reactor(scheduler).Add(() =>
            {
                oneRuns++;
                _ = one.Value;
            });
            scheduler.Pump();
            Assert.Equal(1, oneRuns);
            single.UnsubscribeStale(single.ExecutionCount);
            one.Value = 1;
            scheduler.Pump();
            Assert.Equal(2, oneRuns);

#if NETCOREAPP
            long fastBefore = GC.GetAllocatedBytesForCurrentThread();
#endif
            single.UnsubscribeStale(0);
#if NETCOREAPP
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - fastBefore);
#endif
            Assert.Null(scheduler.StaleRegisterScratch);
            Assert.Empty(one._listeners);
            one.Value = 2;
            scheduler.Pump();
            Assert.Equal(2, oneRuns);

            var many = new Register<int>[3];
            for (int i = 0; i < many.Length; i++)
                many[i] = new Register<int>(i);
            int manyRuns = 0;
            var wide = new Reactor(scheduler).Add(() =>
            {
                manyRuns++;
                for (int i = 0; i < many.Length; i++)
                    _ = many[i].Value;
            });
            scheduler.Pump();
            Assert.Equal(1, manyRuns);
            wide.UnsubscribeStale(0);
            Assert.NotNull(scheduler.StaleRegisterScratch);
            Assert.Empty(scheduler.StaleRegisterScratch);
            foreach (var reg in many)
                Assert.Empty(reg._listeners);
            many[0].Value = 5;
            scheduler.Pump();
            Assert.Equal(1, manyRuns);

            int offRuns = 0;
            var offRegs = new Register<int>[3];
            for (int i = 0; i < offRegs.Length; i++)
                offRegs[i] = new Register<int>(i);
            var off = new Reactor(scheduler).Add(() =>
            {
                offRuns++;
                for (int i = 0; i < offRegs.Length; i++)
                    _ = offRegs[i].Value;
            });
            scheduler.Pump();
            var scratch = scheduler.StaleRegisterScratch;
            var previous = Scheduler.SwapCurrent(null);
            try
            {
#if NETCOREAPP
                long before = GC.GetAllocatedBytesForCurrentThread();
#endif
                off.UnsubscribeStale(0);
#if NETCOREAPP
                Assert.NotEqual(0, GC.GetAllocatedBytesForCurrentThread() - before);
#endif
            }
            finally
            {
                Scheduler.SwapCurrent(previous);
            }

            Assert.Same(scratch, scheduler.StaleRegisterScratch);
            Assert.Empty(scheduler.StaleRegisterScratch);
            foreach (var reg in offRegs)
                Assert.Empty(reg._listeners);
            offRegs[1].Value = 9;
            scheduler.Pump();
            Assert.Equal(1, offRuns);
        }
        finally
        {
            scheduler.Shutdown();
        }
    }

    [Fact(DisplayName = "A one-off huge detach does not leave an oversized scratch list")]
    public void HugeDetachDropsTheOversizedScratchList()
    {
        var scheduler = new ManualScheduler();
        try
        {
            int count = Scheduler.StaleRegisterCapacityCap + 1;
            var regs = new Register<int>[count];
            for (int i = 0; i < count; i++)
                regs[i] = new Register<int>(i);

            var reaction = new Reactor(scheduler).Add(() =>
            {
                for (int i = 0; i < regs.Length; i++)
                    _ = regs[i].Value;
            });
            scheduler.Pump();
            reaction.Dispose();
            scheduler.Pump();

            var scratch = scheduler.StaleRegisterScratch;
            Assert.True(scratch == null || scratch.Capacity <= Scheduler.StaleRegisterCapacityCap);
            if (scratch != null)
                Assert.Empty(scratch);
            foreach (var reg in regs)
                Assert.Empty(reg._listeners);
        }
        finally
        {
            scheduler.Shutdown();
        }
    }

    [DebugOnlyFact(DisplayName = "s12.13 The scratch list does not keep detached registers alive")]
    public void ScratchListDoesNotRetainDetachedRegisters()
    {
        var scheduler = new ManualScheduler();
        try
        {
            var weaks = DropRegistersThroughScratch(scheduler);
            Assert.NotNull(scheduler.StaleRegisterScratch);
            Assert.Empty(scheduler.StaleRegisterScratch);
            GcHelper.Collect();
            foreach (var weak in weaks)
                Assert.False(weak.IsAlive);
        }
        finally
        {
            scheduler.Shutdown();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference[] DropRegistersThroughScratch(ManualScheduler scheduler)
    {
        const int count = 8;
        var regs = new Register<int>[count];
        for (int i = 0; i < count; i++)
            regs[i] = new Register<int>(i);

        var reaction = new Reactor(scheduler).Add(() =>
        {
            for (int i = 0; i < regs.Length; i++)
                _ = regs[i].Value;
        });
        scheduler.Pump();
        reaction.Dispose();
        scheduler.Pump();
        foreach (var reg in regs)
            Assert.Empty(reg._listeners);

        var weaks = new WeakReference[count];
        for (int i = 0; i < count; i++)
            weaks[i] = new WeakReference(regs[i]);
        return weaks;
    }

    static long ExpectedWindow(Register<int>[] cells, int origin, int width)
    {
        long sum = 0;
        for (int i = 0; i < width; i++)
            sum += cells[(origin + i) % cells.Length].Value;
        return sum;
    }

    static long ExpectedPrefix(Register<int>[] cells, int count)
    {
        long sum = 0;
        for (int i = 0; i < count; i++)
            sum += cells[i].Value;
        return sum;
    }
}
