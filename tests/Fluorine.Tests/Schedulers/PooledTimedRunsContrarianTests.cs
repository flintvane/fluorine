using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using Xunit;

namespace Fluorine.Tests;

/// <summary>
/// Contrarian and adversarial tests for PooledScheduler timed runs, shared TimedQueue,
/// Timer rescheduling, single-logical-thread mutual exclusion, Shutdown/CompleteShutdown races,
/// weak-reactor GC, and PuddleScheduler inheritance
/// (semantics.md 11.7, 15.1, 16.1-16.12; semantics-cs.md 2.25-2.34, 3.23, 4.4).
/// </summary>
public class PooledTimedRunsContrarianTests : AcceptanceTest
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

    // ---- Real-clock Timer rescheduling, mutual exclusion, and shutdown races ----

    [Fact(DisplayName = "pooled-time-15 s16.7 s16.12 Timer reschedules earlier for shorter")]
    public void RealClock_ShorterDelayReschedulesArmedLongTimer()
    {
        var s = PooledScheduler.CreateNew("pooled-reschedule");
        var reactor = new Reactor(s);
        int longReactionRan = 0;
        int longActionRan = 0;
        int shortReactionRuns = 0;
        using var shortReactionDone = new ManualResetEventSlim(false);
        using var shortActionDone = new ManualResetEventSlim(false);

        var rLong = reactor.Add(() => Interlocked.Increment(ref longReactionRan));
        var rShort = reactor.Add(() =>
        {
            if (Interlocked.Increment(ref shortReactionRuns) == 2)
                shortReactionDone.Set();
        });
        Harness.Barrier(s);
        Assert.Equal(1, Volatile.Read(ref longReactionRan));
        Assert.Equal(1, Volatile.Read(ref shortReactionRuns));

        // Arm a 60-second timer first, then enqueue shorter delayed items.
        s.Queue(TimeSpan.FromSeconds(60), () => Interlocked.Increment(ref longActionRan));
        rLong.Trigger(TimeSpan.FromSeconds(60));

        rShort.Trigger(TimeSpan.FromMilliseconds(80));
        s.Queue(TimeSpan.FromMilliseconds(100), () => shortActionDone.Set());

        WaitUntil.Event(shortReactionDone, "shorter delayed reaction did not preempt 60s timer");
        WaitUntil.Event(shortActionDone, "shorter delayed action did not preempt 60s timer");

        Assert.Equal(1, Volatile.Read(ref longReactionRan));
        Assert.Equal(0, Volatile.Read(ref longActionRan));
    }

    [Fact(DisplayName = "pooled-time-16 s16.7 Triggering delayed keeps other timers")]
    public void RealClock_PullingDelayedForwardReArmsRemainingTimers()
    {
        var s = PooledScheduler.CreateNew("pooled-rearm");
        var reactor = new Reactor(s);
        int rRuns = 0;
        using var otherTimerDone = new ManualResetEventSlim(false);

        var r = reactor.Add(() => Interlocked.Increment(ref rRuns));
        Harness.Barrier(s);
        Assert.Equal(1, Volatile.Read(ref rRuns));

        r.Trigger(TimeSpan.FromSeconds(60));
        s.Queue(TimeSpan.FromMilliseconds(100), () => otherTimerDone.Set());

        // Pull r forward to immediate: disarms timer for the immediate pump, then RunOne's finally must re-arm for the 100ms action.
        r.Trigger();
        Harness.Barrier(s);
        Assert.Equal(2, Volatile.Read(ref rRuns));

        WaitUntil.Event(otherTimerDone, "remaining delayed action timer was not re-armed after immediate run");
    }

    [Fact(DisplayName = "pooled-time-17 s11.7 s16.12 Timer wakeups never overlap pool runs")]
    public void RealClock_TimerWakeupsAndImmediateWorkNeverOverlap()
    {
        var s = PooledScheduler.CreateNew("pooled-mutex");
        var reactor = new Reactor(s);
        int active = 0;
        int maxActive = 0;
        var errors = new List<Exception>();
        void Handler(Exception ex) { lock (errors) errors.Add(ex); }
        Reactive.UnhandledException += Handler;

        void RecordWork()
        {
            int nowActive = Interlocked.Increment(ref active);
            int observed;
            do
            {
                observed = Volatile.Read(ref maxActive);
                if (nowActive <= observed) break;
            } while (Interlocked.CompareExchange(ref maxActive, nowActive, observed) != observed);
            Thread.SpinWait(5000);
            Interlocked.Decrement(ref active);
        }

        try
        {
            const int delayedActions = 20;
            const int immediateActions = 30;
            using var countdown = new CountdownEvent(delayedActions + immediateActions);

            var r = reactor.Add(RecordWork);
            Harness.Barrier(s);

            for (int i = 0; i < delayedActions; i++)
            {
                int delayMs = 5 + (i % 8) * 5;
                s.Queue(TimeSpan.FromMilliseconds(delayMs), () =>
                {
                    RecordWork();
                    countdown.Signal();
                });
                if (i % 3 == 0)
                    r.Trigger(TimeSpan.FromMilliseconds(delayMs));
            }

            using var start = new ManualResetEventSlim(false);
            var hammer = new Thread(() =>
            {
                start.Wait();
                for (int i = 0; i < immediateActions; i++)
                {
                    s.Queue(() =>
                    {
                        RecordWork();
                        countdown.Signal();
                    });
                    if (i % 5 == 0)
                        r.Trigger();
                }
            });
            hammer.Start();
            start.Set();
            hammer.Join();

            countdown.Wait();
            Harness.Barrier(s);

            Assert.Equal(1, Volatile.Read(ref maxActive));
            Assert.Empty(errors);
        }
        finally
        {
            Reactive.UnhandledException -= Handler;
        }
    }

    [Fact(DisplayName = "pooled-time-18 s11.7 s16.7 Delayed item waits for running item")]
    public void FakeClock_DelayedItemDueDuringRunningItemWaitsUntilItFinishes()
    {
        using var clock = new FakeClock();
        var s = PooledScheduler.CreateNew("pooled-wait-running");
        var reactor = new Reactor(s);
        int reactionRuns = 0;
        int actionRan = 0;

        var r = reactor.Add(() => Interlocked.Increment(ref reactionRuns));
        Harness.Barrier(s);
        Assert.Equal(1, Volatile.Read(ref reactionRuns));

        using (Harness.Gate(s))
        {
            r.Trigger(TimeSpan.FromMilliseconds(50));
            s.Queue(TimeSpan.FromMilliseconds(50), () => Interlocked.Increment(ref actionRan));

            // Advance past deadline while an item is actively running inside RunOne.
            clock.Advance(100);
            Assert.Equal(1, Volatile.Read(ref reactionRuns));
            Assert.Equal(0, Volatile.Read(ref actionRan));
        }

        // Once the running item returns, RunOne's finally drains the now-due items.
        Harness.Barrier(s);
        Assert.Equal(2, Volatile.Read(ref reactionRuns));
        Assert.Equal(1, Volatile.Read(ref actionRan));
    }

    [Fact(DisplayName = "pooled-time-19 s16.10 cs4.4 Shutdown races with firing timers")]
    public void RealClock_ShutdownRacingWithFiringTimersHasNoErrors()
    {
        var errors = new List<Exception>();
        void Handler(Exception ex) { lock (errors) errors.Add(ex); }
        Reactive.UnhandledException += Handler;

        try
        {
            for (int iter = 0; iter < 30; iter++)
            {
                var s = PooledScheduler.CreateNew($"pooled-race-{iter}");
                var reactor = new Reactor(s);
                var r = reactor.Add(() => { });
                Harness.Barrier(s);

                // Arm several short timers so OnTimer fires around Shutdown/CompleteShutdown.
                for (int k = 1; k <= 5; k++)
                    s.Queue(TimeSpan.FromMilliseconds(k * 2), () => { });

                using var start = new ManualResetEventSlim(false);
                var t1 = new Thread(() =>
                {
                    start.Wait();
                    for (int i = 0; i < 40; i++)
                    {
                        s.Queue(TimeSpan.FromMilliseconds(1 + (i % 5)), () => { });
                        r.Trigger(TimeSpan.FromMilliseconds(1 + (i % 5)));
                    }
                });
                var t2 = new Thread(() =>
                {
                    start.Wait();
                    for (int i = 0; i < 40; i++)
                    {
                        r.Suspend(TimeSpan.FromMilliseconds(1 + (i % 5)));
                        r.Trigger();
                    }
                });

                t1.Start();
                t2.Start();
                start.Set();

                s.Shutdown();
                Reactive.Shutdown();

                t1.Join();
                t2.Join();
            }

            Assert.Empty(errors);

            // Confirm PooledScheduler slot is clean after repeated races.
            var after = PooledScheduler.CreateNew("pooled-race-after");
            Harness.Barrier(after);
        }
        finally
        {
            Reactive.UnhandledException -= Handler;
        }
    }

    [Fact(DisplayName = "pooled-time-20 s16.10 cs4.4 Self-shutdown inside delayed reaction")]
    public void FakeClock_SelfShutdownFromDelayedReactionAndActionFinishesAfterItem()
    {
        using var clock = new FakeClock();

        // Part 1: self-shutdown from inside a delayed reaction.
        {
            var s = PooledScheduler.CreateNew("pooled-self-shutdown-r");
            var reactor = new Reactor(s);
            int runs = 0;
            int droppedAction = 0;
            Scheduler currentAfterShutdown = null;
            bool stillAliveBeforeReturn = false;
            var reg = new Register<int>(0);
            int cleanupRuns = 0;

            var r = reactor.Add(() =>
            {
                _ = reg.Value;
                if (Interlocked.Increment(ref runs) == 2)
                {
                    s.Shutdown();
                    currentAfterShutdown = Scheduler.Current;
                    // Reactor cleanup must not have run before the reaction returns.
                    stillAliveBeforeReturn = Volatile.Read(ref cleanupRuns) == 0;
                }
            });
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));

            r.Trigger(TimeSpan.FromSeconds(5));
            s.Queue(TimeSpan.FromSeconds(10), () => Interlocked.Increment(ref droppedAction));

            clock.Advance(TimeSpan.FromSeconds(5));
            // Trigger pump via s.Run; Shutdown finishes after r returns, so WaitOrDie throws ReactiveException.
            Assert.Throws<ReactiveException>(() => s.Run(() => { }));
            Reactive.Shutdown();

            Assert.Equal(2, Volatile.Read(ref runs));
            Assert.Same(s, currentAfterShutdown);
            Assert.True(stillAliveBeforeReturn);
            Assert.Equal(0, Volatile.Read(ref droppedAction));
        }

        // Part 2: self-shutdown from inside a delayed action.
        {
            var s = PooledScheduler.CreateNew("pooled-self-shutdown-a");
            int dropped = 0;
            Scheduler currentAfterShutdown = null;

            s.Queue(TimeSpan.FromSeconds(3), () =>
            {
                s.Shutdown();
                currentAfterShutdown = Scheduler.Current;
            });
            s.Queue(TimeSpan.FromSeconds(6), () => Interlocked.Increment(ref dropped));

            clock.Advance(TimeSpan.FromSeconds(3));
            Assert.Throws<ReactiveException>(() => s.Run(() => { }));
            Reactive.Shutdown();

            Assert.Same(s, currentAfterShutdown);
            Assert.Equal(0, Volatile.Read(ref dropped));
        }
    }

    [Fact(DisplayName = "pooled-time-21 s16.10 cs4.4 Post-shutdown delayed calls ignored")]
    public void PostShutdownDelayedCallsAreDroppedWithoutError()
    {
        var errors = new List<Exception>();
        void Handler(Exception ex) { lock (errors) errors.Add(ex); }
        Reactive.UnhandledException += Handler;

        try
        {
            var s = PooledScheduler.CreateNew("pooled-post-shutdown");
            var reactor = new Reactor(s);
            int runs = 0;
            int actionRan = 0;
            var r = reactor.Add(() => Interlocked.Increment(ref runs));
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));

            s.Shutdown();
            Reactive.Shutdown();

            // None of these may throw ObjectDisposedException or schedule work.
            s.Queue(TimeSpan.FromMilliseconds(10), () => Interlocked.Increment(ref actionRan));
            reactor.Queue(TimeSpan.FromMilliseconds(10), () => Interlocked.Increment(ref actionRan));
            r.Trigger(TimeSpan.FromMilliseconds(10));
            r.Suspend(TimeSpan.FromMilliseconds(10));

            Assert.Equal(1, Volatile.Read(ref runs));
            Assert.Equal(0, Volatile.Read(ref actionRan));
            Assert.Empty(errors);
        }
        finally
        {
            Reactive.UnhandledException -= Handler;
        }
    }

    // ---- Deterministic FakeClock adversarial semantics on PooledScheduler ----

    [Fact(DisplayName = "pooled-time-22 s16.9 s16.11 Nested and mutual re-entry keep timing")]
    public void FakeClock_NestedSelfAndMutualReEntryPreserveOuterTiming()
    {
        using var clock = new FakeClock();
        var s = PooledScheduler.CreateNew("pooled-reentry");
        var reactor = new Reactor(s);

        // Part A: Nested self re-entry from scheduled Run and from inline Execute.
        int selfRuns = 0;
        bool doNestedSelf = false;
        Reaction rSelf = null;
        rSelf = reactor.Add(() =>
        {
            Interlocked.Increment(ref selfRuns);
            if (doNestedSelf)
            {
                doNestedSelf = false;
                rSelf.Trigger(TimeSpan.FromSeconds(4));
                rSelf.Suspend(TimeSpan.FromSeconds(7));
                Reaction.Pause(() => rSelf.Execute());
            }
        });
        Harness.Barrier(s);
        Assert.Equal(1, Volatile.Read(ref selfRuns));

        // From scheduled Run:
        doNestedSelf = true;
        rSelf.Trigger();
        Harness.Barrier(s);
        Assert.Equal(3, Volatile.Read(ref selfRuns)); // outer + nested Execute

        clock.Advance(6999);
        Harness.Barrier(s);
        Assert.Equal(3, Volatile.Read(ref selfRuns));
        clock.Advance(1);
        Harness.Barrier(s);
        Assert.Equal(4, Volatile.Read(ref selfRuns));

        // From inline Execute:
        doNestedSelf = true;
        s.Run(() => rSelf.Execute());
        Assert.Equal(6, Volatile.Read(ref selfRuns));

        clock.Advance(6999);
        Harness.Barrier(s);
        Assert.Equal(6, Volatile.Read(ref selfRuns));
        clock.Advance(1);
        Harness.Barrier(s);
        Assert.Equal(7, Volatile.Read(ref selfRuns));

        // Part B: Mutual re-entry r1 -> r2 -> r1.
        int r1Runs = 0, r2Runs = 0;
        bool armMutual = false;
        Reaction r1 = null, r2 = null;
        r1 = reactor.Add(() =>
        {
            Interlocked.Increment(ref r1Runs);
            if (armMutual)
            {
                armMutual = false;
                r1.Trigger(TimeSpan.FromSeconds(5));
                Reaction.Pause(() => r2.Execute());
            }
        });
        r2 = reactor.Add(() =>
        {
            Interlocked.Increment(ref r2Runs);
            if (r2Runs == 2)
                Reaction.Pause(() => r1.Execute());
        });
        Harness.Barrier(s);
        Assert.Equal(1, Volatile.Read(ref r1Runs));
        Assert.Equal(1, Volatile.Read(ref r2Runs));

        // Pre-existing +9s trigger on r2 must be cleared when r2.Execute() runs.
        r2.Trigger(TimeSpan.FromSeconds(9));
        armMutual = true;
        r1.Trigger();
        Harness.Barrier(s);
        Assert.Equal(3, Volatile.Read(ref r1Runs));
        Assert.Equal(2, Volatile.Read(ref r2Runs));

        clock.Advance(4999);
        Harness.Barrier(s);
        Assert.Equal(3, Volatile.Read(ref r1Runs));

        clock.Advance(1);
        Harness.Barrier(s);
        Assert.Equal(4, Volatile.Read(ref r1Runs)); // r1's +5s trigger survived mutual re-entry

        clock.Advance(TimeSpan.FromSeconds(10));
        Harness.Barrier(s);
        Assert.Equal(2, Volatile.Read(ref r2Runs)); // r2's pre-existing +9s trigger stayed cleared
    }

    [Fact(DisplayName = "pooled-time-23 s16.3 s16.4 Unqueued Suspend never runs reaction")]
    public void FakeClock_UnqueuedSuspendDoesNotRunAndStaysSubscribed()
    {
        using var clock = new FakeClock();
        var s = PooledScheduler.CreateNew("pooled-unqueued-suspend");
        var reactor = new Reactor(s);
        var reg = new Register<int>(0);
        int runs = 0;
        int lastSeen = -1;

        var r = reactor.Add(() =>
        {
            lastSeen = reg.Value;
            Interlocked.Increment(ref runs);
        });
        Harness.Barrier(s);
        Assert.Equal(1, Volatile.Read(ref runs));

        // Suspend without queueing: must not run when suspension ends.
        r.Suspend(TimeSpan.FromSeconds(5));
        clock.Advance(4999);
        Harness.Barrier(s);
        clock.Advance(1);
        Harness.Barrier(s);
        clock.Advance(5000);
        Harness.Barrier(s);
        Assert.Equal(1, Volatile.Read(ref runs));

        // Suspend again, write register twice during suspension: stays subscribed, runs once at +5s seeing latest.
        r.Suspend(TimeSpan.FromSeconds(5));
        reg.Value = 10;
        reg.Value = 20;
        clock.Advance(4999);
        Harness.Barrier(s);
        Assert.Equal(1, Volatile.Read(ref runs));

        clock.Advance(1);
        Harness.Barrier(s);
        Assert.Equal(2, Volatile.Read(ref runs));
        Assert.Equal(20, Volatile.Read(ref lastSeen));
    }

    [Fact(DisplayName = "pooled-time-24 s16.3 Suspend holds already-queued reaction")]
    public void FakeClock_SuspendHoldsAlreadyQueuedReaction()
    {
        using var clock = new FakeClock();
        var s = PooledScheduler.CreateNew("pooled-suspend-queued");
        var reactor = new Reactor(s);
        int runs = 0;

        var r = reactor.Add(() => Interlocked.Increment(ref runs));
        Harness.Barrier(s);
        Assert.Equal(1, Volatile.Read(ref runs));

        using (Harness.Gate(s))
        {
            r.Trigger();
            r.Suspend(TimeSpan.FromSeconds(5));
        }

        Harness.Barrier(s);
        Assert.Equal(1, Volatile.Read(ref runs));

        clock.Advance(4999);
        Harness.Barrier(s);
        Assert.Equal(1, Volatile.Read(ref runs));

        clock.Advance(1);
        Harness.Barrier(s);
        Assert.Equal(2, Volatile.Read(ref runs));
    }

    [Fact(DisplayName = "pooled-time-25 s16.7 s16.12 Mixed due items keep arrival FIFO")]
    public void FakeClock_MixedReactionsAndActionsPreserveFifoAndSequence()
    {
        using var clock = new FakeClock();
        var s = PooledScheduler.CreateNew("pooled-mixed-fifo");
        var reactor = new Reactor(s);
        var log = new List<string>();
        bool record = false;

        var r1 = reactor.Add(() => { if (record) log.Add("r1"); });
        var r2 = reactor.Add(() => { if (record) log.Add("r2"); });
        Harness.Barrier(s);
        record = true;

        r1.Trigger(TimeSpan.FromSeconds(5));
        s.Queue(TimeSpan.FromSeconds(5), () => log.Add("a1"));
        r2.Trigger(TimeSpan.FromSeconds(5));
        s.Queue(TimeSpan.FromSeconds(5), () => log.Add("a2"));

        clock.Advance(TimeSpan.FromSeconds(5));
        Harness.Barrier(s);
        Assert.Equal(new[] { "r1", "a1", "r2", "a2" }, log);

        // Repositioning due time keeps original sequence number for same-deadline ties.
        log.Clear();
        r1.Trigger(TimeSpan.FromSeconds(4)); // seq earlier
        r2.Trigger(TimeSpan.FromSeconds(8)); // seq later
        r1.Suspend(TimeSpan.FromSeconds(8)); // moves r1 to +8s, keeps earlier seq

        clock.Advance(TimeSpan.FromSeconds(8));
        Harness.Barrier(s);
        Assert.Equal(new[] { "r1", "r2" }, log);
    }

    [Fact(DisplayName = "pooled-time-26 s16.10 Reactor Dispose clears delayed reaction")]
    public void FakeClock_ReactorDisposeClearsDelayedReactionAndIgnoresPostDisposeQueue()
    {
        using var clock = new FakeClock();
        var s = PooledScheduler.CreateNew("pooled-reactor-dispose");
        var reactor = new Reactor(s);
        var reg = new Register<int>(0);
        int runs = 0;
        int postDisposeAction = 0;

        var r = reactor.Add(() => { _ = reg.Value; Interlocked.Increment(ref runs); });
        Harness.Barrier(s);
        Assert.Equal(1, Volatile.Read(ref runs));

        r.Suspend(TimeSpan.FromSeconds(60));
        r.Trigger(TimeSpan.FromSeconds(30));
        reactor.Dispose();

        // Delayed action queued on a disposed reactor is ignored.
        reactor.Queue(TimeSpan.FromSeconds(1), () => Interlocked.Increment(ref postDisposeAction));
        reg.Value = 99;

        clock.Advance(TimeSpan.FromSeconds(120));
        Harness.Barrier(s);
        Assert.Equal(1, Volatile.Read(ref runs));
        Assert.Equal(0, Volatile.Read(ref postDisposeAction));
    }

    [Fact(DisplayName = "pooled-time-27 s15.1 s16.12 Throwing delayed item logs and lives")]
    public void FakeClock_ThrowingDelayedReactionAndActionLogAndContinue()
    {
        using var clock = new FakeClock();
        var s = PooledScheduler.CreateNew("pooled-throwing");
        var reactor = new Reactor(s);
        var reg = new Register<int>(7);
        var errors = new List<Exception>();
        void Handler(Exception ex) { lock (errors) errors.Add(ex); }
        Reactive.UnhandledException += Handler;

        try
        {
            int rRuns = 0;
            int afterActionRan = 0;
            int readInAction = 0;

            var r = reactor.Add(() =>
            {
                if (Interlocked.Increment(ref rRuns) == 2)
                    throw new InvalidOperationException("delayed-reaction-boom");
            });
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref rRuns));

            r.Trigger(TimeSpan.FromSeconds(2));
            s.Queue(TimeSpan.FromSeconds(3), () =>
            {
                readInAction = reg.Value; // delayed action does not record reads
                throw new InvalidOperationException("delayed-action-boom");
            });
            s.Queue(TimeSpan.FromSeconds(4), () => Interlocked.Increment(ref afterActionRan));

            clock.Advance(TimeSpan.FromSeconds(4));
            Harness.Barrier(s);

            Assert.Equal(2, Volatile.Read(ref rRuns));
            Assert.Equal(7, Volatile.Read(ref readInAction));
            Assert.Equal(1, Volatile.Read(ref afterActionRan));
            Assert.Equal(2, errors.Count);

            // Scheduler still works for subsequent delayed triggers.
            r.Trigger(TimeSpan.FromSeconds(1));
            clock.Advance(TimeSpan.FromSeconds(1));
            Harness.Barrier(s);
            Assert.Equal(3, Volatile.Read(ref rRuns));
        }
        finally
        {
            Reactive.UnhandledException -= Handler;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference CreateSuspendedWeakReactor(PooledScheduler s, int[] runs)
    {
        var reactor = new Reactor(s, keepAlive: false);
        var r = reactor.Add(() => Interlocked.Increment(ref runs[0]));
        Harness.Barrier(s);
        r.Suspend(TimeSpan.FromSeconds(60));
        return new WeakReference(reactor);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference CreateAndDisposeOnPooled(PooledScheduler s, Register<int> reg, int[] runs)
    {
        var reactor = new Reactor(s, keepAlive: false);
        var r = reactor.Add(() => { _ = reg.Value; Interlocked.Increment(ref runs[0]); });
        Harness.Barrier(s);

        using (Harness.Gate(s))
        {
            r.Dispose();
            r.Suspend(TimeSpan.FromSeconds(30));
            r.Trigger(TimeSpan.FromSeconds(30));
            r.Trigger();
        }
        Harness.Barrier(s);
        return new WeakReference(r);
    }

    [DebugOnlyFact(DisplayName = "pooled-time-28 s16.10 Unqueued Suspend does not pin reactor")]
    public void FakeClock_UnqueuedSuspendAndPostDisposeSuspendDoNotPinWeakReactor()
    {
        using var clock = new FakeClock();
        var s = PooledScheduler.CreateNew("pooled-gc");
        var reg = new Register<int>(0);
        int[] runs = [0];

        // Part 1: unqueued Suspend does not keep a weak reactor alive.
        var weakReactor = CreateSuspendedWeakReactor(s, runs);
        GcHelper.WaitUntilCollected(weakReactor, "unqueued Suspend kept weak reactor alive on PooledScheduler");

        // Part 2: post-Dispose Suspend does not hold back detachment from a live register.
        var weakR = CreateAndDisposeOnPooled(s, reg, runs);
        GcHelper.WaitUntilCollected(weakR, "post-Dispose Suspend held back detachment on PooledScheduler");
        GC.KeepAlive(reg);
    }

    [Fact(DisplayName = "pooled-time-29 cs4.4 s16.12 Sequential pooled schedulers with timer")]
    public void RealClock_SequentialPooledSchedulersDoNotInterfere()
    {
        int firstRan = 0;
        var s1 = PooledScheduler.CreateNew("pooled-seq-1");
        s1.Queue(TimeSpan.FromMilliseconds(100), () => Interlocked.Increment(ref firstRan));
        s1.Shutdown();
        Reactive.Shutdown();

        using var secondDone = new ManualResetEventSlim(false);
        var s2 = PooledScheduler.CreateNew("pooled-seq-2");
        s2.Queue(TimeSpan.FromMilliseconds(80), () => secondDone.Set());
        WaitUntil.Event(secondDone, "second PooledScheduler timer did not fire");

        Assert.Equal(0, Volatile.Read(ref firstRan));
    }

#if !NETFRAMEWORK
    // ---- PuddleScheduler inheritance of PooledScheduler timed runs ----

    [Fact(DisplayName = "pooled-time-30 s16.7 s16.11 PuddleScheduler FakeClock timed runs")]
    public void PuddleScheduler_FakeClockTimedRunsAndExecute()
    {
        using var clock = new FakeClock();
        var puddle = PuddleScheduler.CreateNew("puddle-timed-fake");
        var reactor = new Reactor(puddle);
        int runs = 0;
        int actionRan = 0;
        int droppedAction = 0;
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
        Harness.Barrier(puddle);
        Assert.Equal(1, Volatile.Read(ref runs));

        // Delayed trigger + delayed action.
        r.Trigger(TimeSpan.FromSeconds(3));
        puddle.Queue(TimeSpan.FromSeconds(3), () => Interlocked.Increment(ref actionRan));
        clock.Advance(2999);
        Harness.Barrier(puddle);
        Assert.Equal(1, Volatile.Read(ref runs));
        Assert.Equal(0, Volatile.Read(ref actionRan));

        clock.Advance(1);
        Harness.Barrier(puddle);
        Assert.Equal(2, Volatile.Read(ref runs));
        Assert.Equal(1, Volatile.Read(ref actionRan));

        // PuddleScheduler.Execute on creator thread clears pre-existing timing and preserves inner timing.
        r.Suspend(TimeSpan.FromSeconds(20));
        r.Trigger(TimeSpan.FromSeconds(15));
        scheduleInside = true;
        r.Execute();
        Assert.Equal(3, Volatile.Read(ref runs));

        clock.Advance(4999);
        Harness.Barrier(puddle);
        Assert.Equal(3, Volatile.Read(ref runs));

        clock.Advance(1);
        Harness.Barrier(puddle);
        Assert.Equal(4, Volatile.Read(ref runs));

        // Shutdown drops armed delayed work.
        puddle.Queue(TimeSpan.FromSeconds(30), () => Interlocked.Increment(ref droppedAction));
        puddle.Shutdown();
        Reactive.Shutdown();
        Assert.Equal(0, Volatile.Read(ref droppedAction));
    }

    [Fact(DisplayName = "pooled-time-31 s16.7 s16.10 PuddleScheduler real-clock timer wakeup")]
    public void PuddleScheduler_RealClockTimerWakeupAndShutdown()
    {
        var puddle = PuddleScheduler.CreateNew("puddle-timed-real");
        var reactor = new Reactor(puddle);
        int runs = 0;
        int dropped = 0;
        using var reactionDone = new ManualResetEventSlim(false);
        using var actionDone = new ManualResetEventSlim(false);

        var r = reactor.Add(() =>
        {
            if (Interlocked.Increment(ref runs) == 2)
                reactionDone.Set();
        });
        Harness.Barrier(puddle);
        Assert.Equal(1, Volatile.Read(ref runs));

        r.Trigger(TimeSpan.FromMilliseconds(100));
        puddle.Queue(TimeSpan.FromMilliseconds(100), () => actionDone.Set());

        WaitUntil.Event(reactionDone, "PuddleScheduler delayed reaction did not fire");
        WaitUntil.Event(actionDone, "PuddleScheduler delayed action did not fire");

        puddle.Queue(TimeSpan.FromSeconds(60), () => Interlocked.Increment(ref dropped));
        puddle.Shutdown();
        Reactive.Shutdown();
        Assert.Equal(0, Volatile.Read(ref dropped));
    }

    // ---- s12.13 / cs2.5a: queued and timed runs of weak reactors on PooledScheduler ----

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference[] QueueWeakReactorsOnPooled(PooledScheduler s, bool timed, RunCounter[] counters, out Reactor held, out Hold gate)
    {
        var reactors = new Reactor[3];
        var reactions = new Reaction[3];
        for (int i = 0; i < 3; i++)
        {
            var counter = counters[i];
            var own = new Register<int>(0);
            reactors[i] = new Reactor(s, keepAlive: false);
            reactions[i] = reactors[i].Add(() =>
            {
                var unused = own.Value;
                counter.Hit();
            });
        }
        Harness.Barrier(s);

        // Queue a run of each while the scheduler is held, so none can run before the collection.
        // The gate stays closed until the caller has collected.
        gate = Harness.Gate(s);
        foreach (var r in reactions)
        {
            if (timed) r.Trigger(TimeSpan.FromSeconds(5));
            else r.Trigger();
        }
        held = reactors[2];
        return [new WeakReference(reactors[0]), new WeakReference(reactors[1])];
    }

    [DebugOnlyFact(DisplayName = "pooled-time-32 s12.13 Queued weak run collected, skipped")]
    public void FakeClock_QueuedAndTimedWeakReactorsAreCollectedAndSkippedOnPooled()
    {
        using var clock = new FakeClock();
        foreach (var timed in new[] { false, true })
        {
            var s = PooledScheduler.CreateNew("pooled-weak");
            Hold gate = null;
            try
            {
                var counters = new[] { new RunCounter(), new RunCounter(), new RunCounter() };
                var weak = QueueWeakReactorsOnPooled(s, timed, counters, out var held, out gate);
                Assert.Equal(3, counters[0].N + counters[1].N + counters[2].N);

                GcHelper.Collect();
                Assert.False(weak[0].IsAlive);
                Assert.False(weak[1].IsAlive);
                gate.Dispose(); // let the scheduler dequeue

                if (timed)
                    clock.Advance(TimeSpan.FromSeconds(5));
                var later = 0;
                s.Queue(() => later++);
                Harness.Barrier(s);

                Assert.Equal(1, counters[0].N); // collected: the queued run did not happen
                Assert.Equal(1, counters[1].N);
                Assert.Equal(2, counters[2].N); // held by its owner: ran
                Assert.Equal(1, later);
                GC.KeepAlive(held);
            }
            finally
            {
                gate?.Dispose();
                s.Shutdown();
                Reactive.Shutdown();
            }
        }
    }

    // ---- ES9: Shutdown inside a direct Execute with no pump pending ----

    [Fact(DisplayName = "pooled-time-33 ES9 Shutdown inside direct Execute")]
    public void ShutdownInsideDirectExecuteOnPooledSchedulerFinishes()
    {
        var s = PooledScheduler.CreateNew("pooled-es9");
        int runs = 0;
        bool shutdown = false;
        Scheduler seen = null;
        Reaction r = null;
        r = new Reactor(s).Add(() =>
        {
            Interlocked.Increment(ref runs);
            if (!shutdown) return;
            s.Shutdown();
            seen = Scheduler.Current;
        });
        Harness.Barrier(s);
        Assert.Equal(1, Volatile.Read(ref runs));

        // Make this thread the scheduler's logical thread without a pump turn, and execute directly.
        shutdown = true;
        var previous = Scheduler.SwapCurrent(s);
        try { r.Execute(); }
        finally { Scheduler.SwapCurrent(previous); }
        Assert.Equal(2, Volatile.Read(ref runs));
        Assert.Same(s, seen);

        s.WaitUntilFinished();
        Assert.True(s.IsFinished);
        Reactive.Shutdown();
    }
#endif
}
