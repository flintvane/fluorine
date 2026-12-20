using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Xunit;

namespace Fluorine.Tests;

/// <summary>
/// Timed runs on PooledScheduler: Timer-backed real-clock wakeups, FakeClock deterministic semantics,
/// inline Execute, disposal, shutdown while timer is armed, >25-day clamp, and concurrency stress
/// (semantics.md 16.1-16.12, semantics-cs.md 2.25-2.34, 3.23, 4.4).
/// </summary>
public class PooledTimedRunsTests : AcceptanceTest
{
    sealed class FakeClock : IDisposable
    {
        long _now;

        public FakeClock(long start = 10_000)
        {
            _now = start;
            Scheduler.TestNow = () => Volatile.Read(ref _now);
        }

        public long Now => Volatile.Read(ref _now);

        public void Advance(long ms) => Interlocked.Add(ref _now, ms);
        public void Advance(TimeSpan ts) => Advance((long)ts.TotalMilliseconds);

        public void Dispose()
        {
            Scheduler.TestNow = null;
        }
    }

    static bool WaitFor(Func<bool> condition, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return true;
            Thread.Sleep(10);
        }
        return condition();
    }

    // ---- Real-clock Timer wakeup tests ----

    [Fact(DisplayName = "pooled-time-01 Real clock: Trigger(delay) fires via Timer on pool thread")]
    public void RealClock_DelayedTriggerRunsAfterDelayOnPoolThread()
    {
        var s = PooledScheduler.CreateNew("pooled-delay");
        var reactor = new Reactor(s);
        int runs = 0;
        Scheduler seenCurrent = null;
        bool seenPool = false;

        var r = reactor.Add(() =>
        {
            Interlocked.Increment(ref runs);
            seenCurrent = Scheduler.Current;
            seenPool = Thread.CurrentThread.IsThreadPoolThread;
        });
        Harness.Barrier(s);
        Assert.Equal(1, Volatile.Read(ref runs));

        r.Trigger(TimeSpan.FromMilliseconds(500));
        Thread.Sleep(150);
        Assert.Equal(1, Volatile.Read(ref runs));

        Assert.True(WaitFor(() => Volatile.Read(ref runs) == 2, 3000), "delayed trigger did not fire");
        Assert.Same(s, seenCurrent);
        Assert.True(seenPool);
    }

    [Fact(DisplayName = "pooled-time-02 Real clock: Suspend holds reaction until duration elapses")]
    public void RealClock_SuspendHoldsReactionUntilElapsed()
    {
        var s = PooledScheduler.CreateNew("pooled-suspend");
        var reactor = new Reactor(s);
        int runs = 0;
        var r = reactor.Add(() => Interlocked.Increment(ref runs));
        Harness.Barrier(s);
        Assert.Equal(1, Volatile.Read(ref runs));

        r.Suspend(TimeSpan.FromMilliseconds(500));
        r.Trigger();
        Thread.Sleep(150);
        Assert.Equal(1, Volatile.Read(ref runs));

        Assert.True(WaitFor(() => Volatile.Read(ref runs) == 2, 3000), "suspended reaction did not run after duration");
    }

    [Fact(DisplayName = "pooled-time-03 Real clock: Queue(delay, action) on Scheduler and Reactor")]
    public void RealClock_DelayedActionsFireAfterDelay()
    {
        var s = PooledScheduler.CreateNew("pooled-actions");
        var reactor = new Reactor(s);
        int sRan = 0;
        int rRan = 0;

        s.Queue(TimeSpan.FromMilliseconds(450), () => Interlocked.Increment(ref sRan));
        reactor.Queue(TimeSpan.FromMilliseconds(450), () => Interlocked.Increment(ref rRan));

        Thread.Sleep(150);
        Assert.Equal(0, Volatile.Read(ref sRan));
        Assert.Equal(0, Volatile.Read(ref rRan));

        Assert.True(WaitFor(() => Volatile.Read(ref sRan) == 1 && Volatile.Read(ref rRan) == 1, 3000),
            "delayed actions did not fire");
    }

    [Fact(DisplayName = "pooled-time-04 Real clock: immediate work runs while a long timer is armed")]
    public void RealClock_ImmediateWorkPreemptsLongDelayedItem()
    {
        var s = PooledScheduler.CreateNew("pooled-preempt");
        var reactor = new Reactor(s);
        int delayedRan = 0;
        int immediateRan = 0;

        s.Queue(TimeSpan.FromSeconds(30), () => Interlocked.Increment(ref delayedRan));
        var r = reactor.Add(() => Interlocked.Increment(ref immediateRan));
        Harness.Barrier(s);
        Assert.Equal(1, Volatile.Read(ref immediateRan));

        r.Trigger();
        Harness.Barrier(s);
        Assert.Equal(2, Volatile.Read(ref immediateRan));
        Assert.Equal(0, Volatile.Read(ref delayedRan));
    }

    [Fact(DisplayName = "pooled-time-05 Real clock: Shutdown while idle with armed Timer completes promptly and drops delayed work")]
    public void RealClock_ShutdownWhileTimerArmedDropsWorkAndCompletesPromptly()
    {
        var s = PooledScheduler.CreateNew("pooled-shutdown-armed");
        var reactor = new Reactor(s);
        int runs = 0;
        int actionRan = 0;
        var r = reactor.Add(() => Interlocked.Increment(ref runs));
        Harness.Barrier(s);
        Assert.Equal(1, Volatile.Read(ref runs));

        r.Trigger(TimeSpan.FromSeconds(30));
        s.Queue(TimeSpan.FromSeconds(30), () => Interlocked.Increment(ref actionRan));

        var sw = Stopwatch.StartNew();
        s.Shutdown();
        Reactive.Shutdown();
        sw.Stop();

        Assert.True(sw.ElapsedMilliseconds < 2000, $"Shutdown took {sw.ElapsedMilliseconds}ms");
        Assert.Equal(1, Volatile.Read(ref runs));
        Assert.Equal(0, Volatile.Read(ref actionRan));

        // Ensure another PooledScheduler can be created cleanly after shutdown.
        var s2 = PooledScheduler.CreateNew("pooled-after-shutdown");
        Harness.Barrier(s2);
    }

    [Fact(DisplayName = "pooled-time-06 Real clock: Shutdown from inside running item drops delayed work")]
    public void RealClock_ShutdownFromInsideItemDropsDelayedWork()
    {
        var s = PooledScheduler.CreateNew("pooled-shutdown-inside");
        int delayedRan = 0;
        s.Queue(TimeSpan.FromSeconds(30), () => Interlocked.Increment(ref delayedRan));

        s.Queue(() => s.Shutdown());
        Reactive.Shutdown();

        Assert.Equal(0, Volatile.Read(ref delayedRan));
    }

    // ---- Deterministic FakeClock tests ----

    [Fact(DisplayName = "pooled-time-07 FakeClock: exact millisecond deadline boundary")]
    public void FakeClock_ExactDeadlineBoundary()
    {
        using var clock = new FakeClock();
        var s = PooledScheduler.CreateNew("pooled-boundary");
        var reactor = new Reactor(s);
        int runs = 0;
        var r = reactor.Add(() => Interlocked.Increment(ref runs));
        Harness.Barrier(s);
        Assert.Equal(1, Volatile.Read(ref runs));

        r.Trigger(TimeSpan.FromSeconds(1));
        clock.Advance(999);
        Harness.Barrier(s);
        Assert.Equal(1, Volatile.Read(ref runs));

        clock.Advance(1);
        Harness.Barrier(s);
        Assert.Equal(2, Volatile.Read(ref runs));
    }

    [Fact(DisplayName = "pooled-time-08 FakeClock: earliest Trigger wins, Suspend holds, max(start, suspend) wins")]
    public void FakeClock_TriggerAndSuspendCombineRules()
    {
        using var clock = new FakeClock();
        var s = PooledScheduler.CreateNew("pooled-combine");
        var reactor = new Reactor(s);
        var reg = new Register<int>(0);
        int runs = 0;
        var r = reactor.Add(() => { _ = reg.Value; Interlocked.Increment(ref runs); });
        Harness.Barrier(s);
        Assert.Equal(1, Volatile.Read(ref runs));

        // Multiple future triggers -> earliest (3s) wins.
        r.Trigger(TimeSpan.FromSeconds(10));
        r.Trigger(TimeSpan.FromSeconds(3));
        r.Trigger(TimeSpan.FromSeconds(7));

        // Suspend for 5s -> max(3s, 5s) = 5s; shorter 2s suspend ignored; extending to 6s wins.
        r.Suspend(TimeSpan.FromSeconds(5));
        r.Suspend(TimeSpan.FromSeconds(2));
        r.Suspend(TimeSpan.FromSeconds(6));

        // Register write pulls start to now, but suspension still holds until +6s.
        reg.Value = 1;
        clock.Advance(5999);
        Harness.Barrier(s);
        Assert.Equal(1, Volatile.Read(ref runs));

        clock.Advance(1);
        Harness.Barrier(s);
        Assert.Equal(2, Volatile.Read(ref runs));

        // Ended suspension is forgotten: immediate trigger runs right away.
        r.Trigger();
        Harness.Barrier(s);
        Assert.Equal(3, Volatile.Read(ref runs));
    }

    [Fact(DisplayName = "pooled-time-09 FakeClock: timing resets at run start and Suspend during run throttles next")]
    public void FakeClock_ResetAtRunStartAndSuspendDuringRun()
    {
        using var clock = new FakeClock();
        var s = PooledScheduler.CreateNew("pooled-throttle");
        var reactor = new Reactor(s);
        int runs = 0;
        Reaction r = null;
        r = reactor.Add(() =>
        {
            int n = Interlocked.Increment(ref runs);
            if (n == 2)
            {
                r.Suspend(TimeSpan.FromSeconds(4));
                r.Trigger(TimeSpan.FromSeconds(2));
            }
        });
        Harness.Barrier(s);
        Assert.Equal(1, Volatile.Read(ref runs));

        r.Trigger();
        Harness.Barrier(s);
        Assert.Equal(2, Volatile.Read(ref runs));

        clock.Advance(3999);
        Harness.Barrier(s);
        Assert.Equal(2, Volatile.Read(ref runs));

        clock.Advance(1);
        Harness.Barrier(s);
        Assert.Equal(3, Volatile.Read(ref runs));
    }

    [Fact(DisplayName = "pooled-time-10 FakeClock: inline Execute clears suspension, cancels future trigger, preserves inner timing")]
    public void FakeClock_InlineExecuteSemantics()
    {
        using var clock = new FakeClock();
        var s = PooledScheduler.CreateNew("pooled-exec");
        var reactor = new Reactor(s);
        int runs = 0;
        bool scheduleInside = false;
        Reaction r = null;
        r = reactor.Add(() =>
        {
            Interlocked.Increment(ref runs);
            if (scheduleInside)
            {
                scheduleInside = false;
                r.Trigger(TimeSpan.FromSeconds(2));
                r.Suspend(TimeSpan.FromSeconds(5));
            }
        });
        Harness.Barrier(s);
        Assert.Equal(1, Volatile.Read(ref runs));

        r.Suspend(TimeSpan.FromSeconds(20));
        r.Trigger(TimeSpan.FromSeconds(15));
        scheduleInside = true;
        s.Run(() => r.Execute());
        Assert.Equal(2, Volatile.Read(ref runs));

        clock.Advance(4999);
        Harness.Barrier(s);
        Assert.Equal(2, Volatile.Read(ref runs));

        clock.Advance(1);
        Harness.Barrier(s);
        Assert.Equal(3, Volatile.Read(ref runs));

        // Old 15s / 20s timing is gone.
        clock.Advance(TimeSpan.FromSeconds(30));
        Harness.Barrier(s);
        Assert.Equal(3, Volatile.Read(ref runs));
    }

    [Fact(DisplayName = "pooled-time-11 FakeClock: Dispose clears suspension, detaches immediately, ignores post-dispose timing")]
    public void FakeClock_DisposeClearsSuspensionAndIgnoresPostDisposeTiming()
    {
        using var clock = new FakeClock();
        var s = PooledScheduler.CreateNew("pooled-dispose");
        var reactor = new Reactor(s);
        var reg = new Register<int>(0);
        int runs = 0;
        var r = reactor.Add(() => { _ = reg.Value; Interlocked.Increment(ref runs); });
        Harness.Barrier(s);
        Assert.Equal(1, Volatile.Read(ref runs));

        r.Suspend(TimeSpan.FromSeconds(60));
        r.Trigger(TimeSpan.FromSeconds(30));
        r.Dispose();

        // Post-dispose calls must neither postpone detach nor re-queue.
        r.Suspend(TimeSpan.FromSeconds(60));
        r.Trigger(TimeSpan.FromSeconds(10));
        r.Trigger();

        Harness.Barrier(s);
        // Reaction detached immediately; register write no longer triggers it.
        reg.Value = 42;
        clock.Advance(TimeSpan.FromSeconds(120));
        Harness.Barrier(s);
        Assert.Equal(1, Volatile.Read(ref runs));
    }

    [Fact(DisplayName = "pooled-time-12 FakeClock: delayed actions deadline order, FIFO tie-breaking, immediate beats delayed")]
    public void FakeClock_DelayedActionsOrderAndTieBreaking()
    {
        using var clock = new FakeClock();
        var s = PooledScheduler.CreateNew("pooled-order");
        var reactor = new Reactor(s);
        var log = new List<string>();

        s.Queue(TimeSpan.FromSeconds(5), () => log.Add("5s-a"));
        reactor.Queue(TimeSpan.FromSeconds(5), () => log.Add("5s-b"));
        s.Queue(TimeSpan.FromSeconds(2), () => log.Add("2s-a"));
        reactor.Queue(TimeSpan.FromSeconds(2), () => log.Add("2s-b"));
        s.Queue(() => log.Add("now"));
        s.Queue(TimeSpan.FromSeconds(1), null); // null ignored

        Harness.Barrier(s);
        Assert.Equal(new[] { "now" }, log);

        clock.Advance(TimeSpan.FromSeconds(2));
        Harness.Barrier(s);
        Assert.Equal(new[] { "now", "2s-a", "2s-b" }, log);

        clock.Advance(TimeSpan.FromSeconds(3));
        Harness.Barrier(s);
        Assert.Equal(new[] { "now", "2s-a", "2s-b", "5s-a", "5s-b" }, log);
    }

    [Fact(DisplayName = "pooled-time-13 FakeClock: 365-day delay does not overflow Timer.Change")]
    public void FakeClock_DelayOver25DaysDoesNotOverflowTimer()
    {
        using var clock = new FakeClock();
        var s = PooledScheduler.CreateNew("pooled-365d");
        int ran = 0;

        s.Queue(TimeSpan.FromDays(365), () => Interlocked.Increment(ref ran));
        Harness.Barrier(s);
        Assert.Equal(0, Volatile.Read(ref ran));

        clock.Advance(TimeSpan.FromDays(364));
        Harness.Barrier(s);
        Assert.Equal(0, Volatile.Read(ref ran));

        clock.Advance(TimeSpan.FromDays(1));
        Harness.Barrier(s);
        Assert.Equal(1, Volatile.Read(ref ran));
    }

    [Fact(DisplayName = "pooled-time-14 FakeClock: 4-thread concurrency stress on PooledScheduler")]
    public void FakeClock_ConcurrencyStress()
    {
        using var clock = new FakeClock();
        var s = PooledScheduler.CreateNew("pooled-stress");
        var reactor = new Reactor(s);
        var reg = new Register<int>(0);
        int runs = 0;
        var r = reactor.Add(() => { _ = reg.Value; Interlocked.Increment(ref runs); });
        Harness.Barrier(s);

        using var start = new ManualResetEventSlim(false);
        var threads = new Thread[4];
        for (int t = 0; t < threads.Length; t++)
        {
            int id = t;
            threads[t] = new Thread(() =>
            {
                start.Wait();
                for (int i = 0; i < 200; i++)
                {
                    switch ((i + id) % 4)
                    {
                        case 0: r.Trigger(TimeSpan.FromMilliseconds(50)); break;
                        case 1: r.Suspend(TimeSpan.FromMilliseconds(20)); break;
                        case 2: r.Trigger(); break;
                        case 3: reg.Value = i; break;
                    }
                    if (i % 10 == 0)
                        clock.Advance(25);
                }
            });
            threads[t].Start();
        }

        start.Set();
        foreach (var th in threads)
            th.Join();

        clock.Advance(TimeSpan.FromSeconds(10));
        Harness.Barrier(s);
        Assert.True(Volatile.Read(ref runs) >= 2);
    }
}
