using System;
using System.Collections.Generic;
using System.Threading;
using Xunit;

namespace Fluorine.Tests;

/// <summary>
/// Timed runs on WinFormsScheduler (semantics.md 16.1-16.12, semantics-cs.md 2.25-2.34, 3.23, 5.x).
/// The fake clock makes deadlines exact; after each clock change a barrier (or a trigger) makes the
/// WinForms message loop re-check its queue, because the WinForms timer itself runs on the real clock.
/// Real-clock tests only wait for an event that the delayed work sets.
/// </summary>
public class WinFormsTimedRunsTests : AcceptanceTest
{
    sealed class FakeClock : IDisposable
    {
        long _now;

        public FakeClock(long start = 10_000)
        {
            _now = start;
            Scheduler.TestNow = () => Volatile.Read(ref _now);
        }

        public void Advance(long ms) => Interlocked.Add(ref _now, ms);

        public void Dispose() => Scheduler.TestNow = null;
    }

    static TimeSpan Ms(long ms) => TimeSpan.FromMilliseconds(ms);
    static readonly TimeSpan Long = TimeSpan.FromSeconds(60);

    // ---- Fake clock: semantics ----

    [Fact(DisplayName = "wf-time-01 Delayed trigger exact ms boundary")]
    public void DelayedTriggerRunsAtItsDeadlineOnTheWinFormsThread()
    {
        using var clock = new FakeClock();
        using var loop = WinFormsLoop.Start();
        var s = loop.Scheduler;
        var runs = 0;
        Thread ranOn = null;
        var r = new Reactor(s).Add(() =>
        {
            Interlocked.Increment(ref runs);
            ranOn = Thread.CurrentThread;
        });
        Harness.Barrier(s);
        Assert.Equal(1, runs);

        r.Trigger(Ms(1000));
        Harness.Barrier(s);
        Assert.Equal(1, runs);

        clock.Advance(999);
        Harness.Barrier(s);
        Assert.Equal(1, runs);

        clock.Advance(1);
        Harness.Barrier(s);
        Assert.Equal(2, runs);
        Assert.Same(loop.Thread, ranOn);
    }

    [Fact(DisplayName = "wf-time-02 New trigger moves future start to now")]
    public void OrdinaryTriggerAndRegisterWriteMoveFutureStartToNow()
    {
        using var clock = new FakeClock();
        using var loop = WinFormsLoop.Start();
        var s = loop.Scheduler;
        var reg = new Register<int>(0);
        int a = 0, b = 0;
        var reactor = new Reactor(s);
        var ra = reactor.Add(() => Interlocked.Increment(ref a));
        var rb = reactor.Add(() =>
        {
            _ = reg.Value;
            Interlocked.Increment(ref b);
        });
        Harness.Barrier(s);

        ra.Trigger(Long);
        rb.Trigger(Long);
        Harness.Barrier(s);
        Assert.Equal(1, a);
        Assert.Equal(1, b);

        ra.Trigger();
        Harness.Barrier(s);
        Assert.Equal(2, a);

        reg.Value = 1;
        Harness.Barrier(s);
        Assert.Equal(2, b);

        // The old 60s deadlines are gone: no extra runs later.
        clock.Advance(120_000);
        Harness.Barrier(s);
        Assert.Equal(2, a);
        Assert.Equal(2, b);
    }

    [Fact(DisplayName = "wf-time-03 Earliest future trigger wins once")]
    public void EarliestFutureTriggerWins()
    {
        using var clock = new FakeClock();
        using var loop = WinFormsLoop.Start();
        var s = loop.Scheduler;
        var runs = 0;
        var r = new Reactor(s).Add(() => Interlocked.Increment(ref runs));
        Harness.Barrier(s);

        r.Trigger(Ms(10_000));
        r.Trigger(Ms(3000));
        r.Trigger(Ms(7000));
        clock.Advance(2999);
        Harness.Barrier(s);
        Assert.Equal(1, runs);

        clock.Advance(1);
        Harness.Barrier(s);
        Assert.Equal(2, runs);

        clock.Advance(20_000);
        Harness.Barrier(s);
        Assert.Equal(2, runs);
    }

    [Fact(DisplayName = "wf-time-04 Suspend: unqueued never, queued held")]
    public void SuspensionRunsOnlyAQueuedReactionWhenItEnds()
    {
        using var clock = new FakeClock();
        using var loop = WinFormsLoop.Start();
        var s = loop.Scheduler;
        var reg = new Register<int>(0);
        int runs = 0, seen = -1;
        var r = new Reactor(s).Add(() => { seen = reg.Value; Interlocked.Increment(ref runs); });
        Harness.Barrier(s);
        Assert.Equal(1, runs);

        // Not queued: the end of the suspension runs nothing.
        r.Suspend(Ms(5000));
        clock.Advance(5000);
        Harness.Barrier(s);
        Assert.Equal(1, runs);

        // Queued during the suspension by a register write; a shorter suspension does not shorten it.
        r.Suspend(Ms(5000));
        reg.Value = 7;
        r.Suspend(Ms(2000));
        clock.Advance(4999);
        Harness.Barrier(s);
        Assert.Equal(1, runs);

        clock.Advance(1);
        Harness.Barrier(s);
        Assert.Equal(2, runs);
        Assert.Equal(7, seen);
    }

    [Fact(DisplayName = "wf-time-05 Execute clears old, keeps own timing")]
    public void InlineExecuteOverridesTimingAndKeepsTimingSetInside()
    {
        using var clock = new FakeClock();
        using var loop = WinFormsLoop.Start();
        var s = loop.Scheduler;
        var runs = 0;
        var setTiming = false;
        Reaction r = null;
        r = new Reactor(s).Add(() =>
        {
            Interlocked.Increment(ref runs);
            if (setTiming)
            {
                setTiming = false;
                r.Trigger(Ms(2000));
                r.Suspend(Ms(5000));
            }
        });
        Harness.Barrier(s);

        r.Suspend(Ms(20_000));
        r.Trigger(Ms(15_000));
        setTiming = true;
        s.Run(() => r.Execute());
        Assert.Equal(2, runs);

        clock.Advance(4999);
        Harness.Barrier(s);
        Assert.Equal(2, runs);
        clock.Advance(1);
        Harness.Barrier(s);
        Assert.Equal(3, runs);

        clock.Advance(30_000);
        Harness.Barrier(s);
        Assert.Equal(3, runs);
    }

    [Fact(DisplayName = "wf-time-06 Nested self re-entry keeps timing")]
    public void NestedSelfReEntryDoesNotResetTiming()
    {
        using var clock = new FakeClock();
        using var loop = WinFormsLoop.Start();
        var s = loop.Scheduler;
        var runs = 0;
        var nest = false;
        Reaction r = null;
        r = new Reactor(s).Add(() =>
        {
            Interlocked.Increment(ref runs);
            if (nest)
            {
                nest = false;
                r.Trigger(Ms(4000));
                r.Suspend(Ms(7000));
                Reaction.Pause(() => r.Execute());
            }
        });
        Harness.Barrier(s);

        nest = true;
        r.Trigger();
        Harness.Barrier(s);
        Assert.Equal(3, runs); // outer run + nested inline run

        clock.Advance(6999);
        Harness.Barrier(s);
        Assert.Equal(3, runs);
        clock.Advance(1);
        Harness.Barrier(s);
        Assert.Equal(4, runs);
    }

    [Fact(DisplayName = "wf-time-07 Delayed actions: deadline, FIFO, thread")]
    public void DelayedActionsRunInDeadlineThenArrivalOrderOnWinFormsThread()
    {
        using var clock = new FakeClock();
        using var loop = WinFormsLoop.Start();
        var s = loop.Scheduler;
        var reactor = new Reactor(s);
        var order = new List<string>();
        var threads = new List<Thread>();
        void Record(string what) { order.Add(what); threads.Add(Thread.CurrentThread); }

        s.Queue(Ms(5000), () => Record("5a"));
        reactor.Queue(Ms(2000), () => Record("2a"));
        s.Queue(Ms(2000), () => Record("2b"));
        reactor.Queue(Ms(5000), () => Record("5b"));
        s.Queue(() => Record("now"));
        Harness.Barrier(s);
        Assert.Equal(new[] { "now" }, order);

        clock.Advance(2000);
        Harness.Barrier(s);
        Assert.Equal(new[] { "now", "2a", "2b" }, order);

        clock.Advance(3000);
        Harness.Barrier(s);
        Assert.Equal(new[] { "now", "2a", "2b", "5a", "5b" }, order);
        Assert.All(threads, t => Assert.Same(loop.Thread, t));
    }

    [Fact(DisplayName = "wf-time-08 Dispose clears suspension, ignores later")]
    public void DisposeClearsSuspensionAndIgnoresLaterTimingCalls()
    {
        using var clock = new FakeClock();
        using var loop = WinFormsLoop.Start();
        var s = loop.Scheduler;
        var reg = new Register<int>(0);
        var runs = 0;
        var reactor = new Reactor(s);
        var r = reactor.Add(() =>
        {
            _ = reg.Value;
            Interlocked.Increment(ref runs);
        });
        Harness.Barrier(s);

        r.Suspend(Long);
        r.Trigger(Ms(30_000));
        reactor.Dispose();
        Harness.Barrier(s); // the detaching run is not held back

        r.Suspend(Ms(30_000));
        r.Trigger(Ms(1000));
        reg.Value = 42;
        reactor.Queue(Ms(1000), () => Interlocked.Increment(ref runs));
        clock.Advance(120_000);
        Harness.Barrier(s);
        Assert.Equal(1, runs);
    }

    // ---- Real clock: WinForms timer ----

    [Fact(DisplayName = "wf-time-10 Real clock: timer wakes delayed work")]
    public void RealClockTimerRunsDelayedReactionAndAction()
    {
        using var loop = WinFormsLoop.Start();
        var s = loop.Scheduler;
        var runs = 0;
        Thread reactionThread = null, actionThread = null;
        using var reactionDone = new ManualResetEventSlim(false);
        using var actionDone = new ManualResetEventSlim(false);
        var reactor = new Reactor(s);
        var r = reactor.Add(() =>
        {
            if (Interlocked.Increment(ref runs) == 2)
            {
                reactionThread = Thread.CurrentThread;
                reactionDone.Set();
            }
        });
        Harness.Barrier(s);

        r.Trigger(Ms(50));
        reactor.Queue(Ms(80), () => { actionThread = Thread.CurrentThread; actionDone.Set(); });
        Harness.Wait(reactionDone.WaitHandle, "delayed reaction via WinForms timer");
        Harness.Wait(actionDone.WaitHandle, "delayed action via WinForms timer");
        Assert.Equal(2, runs);
        Assert.Same(loop.Thread, reactionThread);
        Assert.Same(loop.Thread, actionThread);
    }

    [Fact(DisplayName = "wf-time-11 Real clock: short delay beats armed long")]
    public void RealClockShorterDelayIsNotHeldByAnArmedLongTimer()
    {
        using var loop = WinFormsLoop.Start();
        var s = loop.Scheduler;
        using var shortDone = new ManualResetEventSlim(false);
        var longRan = 0;

        s.Queue(Long, () => Interlocked.Increment(ref longRan));
        s.Queue(Ms(50), shortDone.Set);
        Harness.Wait(shortDone.WaitHandle, "short delayed action behind a 60s timer");
        Assert.Equal(0, longRan);
    }

    [Fact(DisplayName = "wf-time-12 Real clock: trigger pulls delayed run")]
    public void RealClockTriggerRunsDelayedReactionNowAndKeepsOtherTimers()
    {
        using var loop = WinFormsLoop.Start();
        var s = loop.Scheduler;
        int runs = 0, laterRan = 0;
        using var pulled = new ManualResetEventSlim(false);
        using var laterDone = new ManualResetEventSlim(false);
        var reactor = new Reactor(s);
        var r = reactor.Add(() =>
        {
            if (Interlocked.Increment(ref runs) == 2)
                pulled.Set();
        });
        Harness.Barrier(s);

        r.Trigger(Long);
        reactor.Queue(Ms(100), () => { Interlocked.Increment(ref laterRan); laterDone.Set(); });
        Harness.Barrier(s);
        Assert.Equal(1, runs);

        r.Trigger();
        Harness.Wait(pulled.WaitHandle, "delayed reaction pulled forward");
        Assert.Equal(2, runs);

        // The other delayed action still has its own timer.
        Harness.Wait(laterDone.WaitHandle, "100ms action after pulling another item forward");
        Assert.Equal(1, laterRan);
    }

    // ---- Shutdown ----

    [Fact(DisplayName = "wf-time-13 Attached: Shutdown drops delayed work")]
    public void AttachedShutdownDropsDelayedWorkAndDelayedCallsAfterIt()
    {
        using var loop = WinFormsLoop.Start();
        var s = loop.Scheduler;
        var ran = 0;
        var reactor = new Reactor(s);
        var r = reactor.Add(() => Interlocked.Increment(ref ran));
        Harness.Barrier(s);
        var before = ran;

        r.Trigger(Long);
        s.Queue(Long, () => Interlocked.Increment(ref ran));
        reactor.Queue(Long, () => Interlocked.Increment(ref ran));
        Harness.Barrier(s);

        s.Shutdown();
        s.WaitUntilFinished();

        // Delayed calls after the shutdown are ignored.
        s.Queue(Ms(1), () => Interlocked.Increment(ref ran));
        r.Trigger(Ms(1));
        loop.Form.Invoke((Action)(() => { }));
        Assert.Equal(before, ran);
        Assert.True(loop.Thread.IsAlive, "attached WinForms loop keeps running");
    }

    [Fact(DisplayName = "wf-time-14 Created: Shutdown drops delayed work")]
    public void CreatedShutdownDropsDelayedWorkAndEndsTheMessageLoop()
    {
        var s = WinFormsScheduler.CreateNew("wf-time-14");
        var ran = 0;
        var reactor = new Reactor(s);
        var r = reactor.Add(() => Interlocked.Increment(ref ran));
        Harness.Barrier(s);

        r.Trigger(Long);
        s.Queue(Long, () => Interlocked.Increment(ref ran));
        Harness.Barrier(s);

        s.Shutdown();
        s.WaitUntilFinished();
        Assert.Equal(1, ran);
        Assert.True(s.IsFinished);
    }

    [Fact(DisplayName = "wf-time-15 Self-shutdown inside delayed work")]
    public void ShutdownFromInsideDelayedWorkFinishesAfterItReturns()
    {
        using var clock = new FakeClock();

        // Created scheduler, shutdown from a delayed reaction.
        var created = WinFormsScheduler.CreateNew("wf-time-15");
        Scheduler seenDuring = null, seenAfter = null;
        var afterRan = 0;
        var armed = false;
        var rc = new Reactor(created).Add(() =>
        {
            if (!armed) return;
            armed = false;
            created.Shutdown();
            seenDuring = Scheduler.Current;
            created.Queue(() => Interlocked.Increment(ref afterRan));
        });
        Harness.Barrier(created);
        armed = true;
        rc.Trigger(Ms(1000));
        Harness.Barrier(created);
        clock.Advance(1000);
        created.Queue(Long, () => { }); // makes the message loop re-check; the reaction is due
        created.WaitUntilFinished();
        Assert.Same(created, seenDuring);
        Assert.Equal(0, afterRan);

        // Attached scheduler, shutdown from a delayed action.
        using var loop = WinFormsLoop.Start();
        var attached = loop.Scheduler;
        loop.Form.Invoke((Action)(() =>
        {
            attached.Queue(Ms(1000), () =>
            {
                attached.Shutdown();
                seenAfter = Scheduler.Current;
                attached.Queue(() => Interlocked.Increment(ref afterRan));
            });
        }));
        clock.Advance(1000);
        attached.Queue(Long, () => { }); // makes the message loop re-check; the action is due and shuts down
        attached.WaitUntilFinished();
        loop.Form.Invoke((Action)(() => { }));
        Assert.Same(attached, seenAfter);
        Assert.Equal(0, afterRan);
    }

    [Fact(DisplayName = "wf-time-16 Created: timer wakes delayed work")]
    public void CreatedRealClockTimerRunsDelayedReactionAndAction()
    {
        var s = WinFormsScheduler.CreateNew("wf-time-16");
        var loopThread = Harness.ThreadOf(s);
        var runs = 0;
        Thread reactionThread = null, actionThread = null;
        using var reactionDone = new ManualResetEventSlim(false);
        using var actionDone = new ManualResetEventSlim(false);
        var reactor = new Reactor(s);
        var r = reactor.Add(() =>
        {
            if (Interlocked.Increment(ref runs) == 2)
            {
                reactionThread = Thread.CurrentThread;
                reactionDone.Set();
            }
        });
        Harness.Barrier(s);

        r.Trigger(Ms(50));
        reactor.Queue(Ms(80), () => { actionThread = Thread.CurrentThread; actionDone.Set(); });
        Harness.Wait(reactionDone.WaitHandle, "delayed reaction via WinForms timer on created loop");
        Harness.Wait(actionDone.WaitHandle, "delayed action via WinForms timer on created loop");
        Assert.Equal(2, runs);
        Assert.Same(loopThread, reactionThread);
        Assert.Same(loopThread, actionThread);

        s.Shutdown();
        s.WaitUntilFinished();
    }
}
