#if !NETFRAMEWORK
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;
using Xunit;

namespace Fluorine.Tests;

/// <summary>
/// Timed runs on CircuitScheduler (semantics.md 16.1-16.12, semantics-cs.md 2.25-2.34, 3.23).
/// A CircuitLoop stands in for a Blazor circuit: one background thread with its own SynchronizationContext
/// runs every posted callback in order, so it is the circuit's logical thread.
/// The fake clock makes deadlines exact; after each clock change a barrier makes the scheduler re-check
/// its queue, because the Timer itself runs on the real clock.
/// Real-clock tests only wait for an event that the delayed work sets.
/// </summary>
public class CircuitTimedRunsTests : AcceptanceTest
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

    /// <summary>Queues posted callbacks; the loop thread runs them one at a time, in post order.</summary>
    sealed class CircuitContext : SynchronizationContext
    {
        public readonly BlockingCollection<(SendOrPostCallback Callback, object State)> Queue = new();

        public override void Post(SendOrPostCallback d, object state)
        {
            try { Queue.Add((d, state)); }
            catch (InvalidOperationException) { } // the loop has ended; a late post has nowhere to go
        }

        public override void Send(SendOrPostCallback d, object state) =>
            throw new NotSupportedException("the circuit loop only posts");
    }

    /// <summary>A stand-in circuit: a loop thread whose SynchronizationContext is the circuit's dispatcher.</summary>
    sealed class CircuitLoop : IDisposable
    {
        readonly CircuitContext _context = new();
        readonly Thread _thread;
        CircuitScheduler _scheduler;

        CircuitLoop()
        {
            using var ready = new ManualResetEventSlim(false);
            Exception error = null;
            _thread = new Thread(() =>
            {
                SynchronizationContext.SetSynchronizationContext(_context);
                try { _scheduler = new CircuitScheduler(); }
                catch (Exception ex) { error = ex; }
                finally { ready.Set(); }
                if (error != null) return;
                foreach (var (callback, state) in _context.Queue.GetConsumingEnumerable())
                    callback(state);
            }) { IsBackground = true, Name = "circuit-loop" };
            _thread.Start();
            ready.Wait();
            if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
        }

        public static CircuitLoop Start() => new();

        public CircuitScheduler Scheduler => _scheduler;
        public SynchronizationContext Context => _context;
        public Thread Thread => _thread;

        /// <summary>Runs <paramref name="action"/> on the circuit loop, as a Blazor event would, and waits for it.</summary>
        public void Invoke(Action action)
        {
            using var done = new ManualResetEventSlim(false);
            Exception error = null;
            _context.Post(_ =>
            {
                try { action(); }
                catch (Exception ex) { error = ex; }
                finally { done.Set(); }
            }, null);
            done.Wait();
            if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
        }

        public void Dispose()
        {
            // Shut the scheduler down first, while the loop still runs its posted turns.
            if (!_scheduler.IsFinished)
            {
                _scheduler.Shutdown();
                _scheduler.WaitUntilFinished();
            }
            _context.Queue.CompleteAdding();
            _thread.Join();
        }
    }

    static TimeSpan Ms(long ms) => TimeSpan.FromMilliseconds(ms);
    static readonly TimeSpan Long = TimeSpan.FromSeconds(60);

    // ---- Fake clock: semantics ----

    [Fact(DisplayName = "circ-time-01 Delayed trigger exact ms boundary")]
    public void DelayedTriggerRunsAtItsDeadlineOnTheCircuitLoop()
    {
        using var clock = new FakeClock();
        using var loop = CircuitLoop.Start();
        var s = loop.Scheduler;
        var runs = 0;
        SynchronizationContext ranOn = null;
        Scheduler current = null;
        var r = new Reactor(s).Add(() =>
        {
            Interlocked.Increment(ref runs);
            ranOn = SynchronizationContext.Current;
            current = Scheduler.Current;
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
        Assert.Same(loop.Context, ranOn);
        Assert.Same(s, current);
    }

    [Fact(DisplayName = "circ-time-02 New trigger moves future start to now")]
    public void OrdinaryTriggerAndRegisterWriteMoveFutureStartToNow()
    {
        using var clock = new FakeClock();
        using var loop = CircuitLoop.Start();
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

    [Fact(DisplayName = "circ-time-03 Earliest future trigger wins once")]
    public void EarliestFutureTriggerWins()
    {
        using var clock = new FakeClock();
        using var loop = CircuitLoop.Start();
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

    [Fact(DisplayName = "circ-time-04 Suspend: unqueued never, queued held")]
    public void SuspensionRunsOnlyAQueuedReactionWhenItEnds()
    {
        using var clock = new FakeClock();
        using var loop = CircuitLoop.Start();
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

    [Fact(DisplayName = "circ-time-05 Execute clears old, keeps own timing")]
    public void InlineExecuteOnTheCircuitLoopOverridesTimingAndKeepsTimingSetInside()
    {
        using var clock = new FakeClock();
        using var loop = CircuitLoop.Start();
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
        // As AutoRender does: Execute straight from the circuit loop, outside any queued item.
        loop.Invoke(() => s.Execute(r));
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

    [Fact(DisplayName = "circ-time-06 Nested self re-entry keeps timing")]
    public void NestedSelfReEntryDoesNotResetTiming()
    {
        using var clock = new FakeClock();
        using var loop = CircuitLoop.Start();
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

    [Fact(DisplayName = "circ-time-07 Delayed actions: deadline, FIFO, loop")]
    public void DelayedActionsRunInDeadlineThenArrivalOrderOnTheCircuitLoop()
    {
        using var clock = new FakeClock();
        using var loop = CircuitLoop.Start();
        var s = loop.Scheduler;
        var reactor = new Reactor(s);
        var order = new List<string>();
        var contexts = new List<SynchronizationContext>();
        void Record(string what) { order.Add(what); contexts.Add(SynchronizationContext.Current); }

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
        Assert.All(contexts, c => Assert.Same(loop.Context, c));
    }

    [Fact(DisplayName = "circ-time-08 Dispose clears suspension, ignores later")]
    public void DisposeClearsSuspensionAndIgnoresLaterTimingCalls()
    {
        using var clock = new FakeClock();
        using var loop = CircuitLoop.Start();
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

    [Fact(DisplayName = "circ-time-09 RunAfter reruns, RunNotBefore holds")]
    public void RunAfterInsideARunRerunsAfterTheDelayAndRunNotBeforeHoldsIt()
    {
        using var clock = new FakeClock();
        using var loop = CircuitLoop.Start();
        var s = loop.Scheduler;
        var runs = 0;
        var hold = false;
        var r = new Reactor(s).Add(() =>
        {
            Interlocked.Increment(ref runs);
            Reaction.RunAfter(Ms(1000));
            if (hold) Reaction.RunNotBefore(Ms(3000));
        });
        Harness.Barrier(s); // the first run queues its own rerun 1s later
        Assert.Equal(1, runs);

        clock.Advance(999);
        Harness.Barrier(s);
        Assert.Equal(1, runs);
        clock.Advance(1);
        Harness.Barrier(s);
        Assert.Equal(2, runs);

        hold = true;
        clock.Advance(1000);
        Harness.Barrier(s); // run 3, which holds itself for 3s although it also asks for 1s
        Assert.Equal(3, runs);
        hold = false;

        clock.Advance(2999);
        Harness.Barrier(s);
        Assert.Equal(3, runs);
        clock.Advance(1);
        Harness.Barrier(s);
        Assert.Equal(4, runs);
    }

    // ---- Real clock: Timer ----

    [Fact(DisplayName = "circ-time-10 Real clock: timer wakes delayed work")]
    public void RealClockTimerRunsDelayedReactionAndActionOnTheCircuitLoop()
    {
        using var loop = CircuitLoop.Start();
        var s = loop.Scheduler;
        var runs = 0;
        SynchronizationContext reactionContext = null, actionContext = null;
        Scheduler reactionCurrent = null, actionCurrent = null;
        using var reactionDone = new ManualResetEventSlim(false);
        using var actionDone = new ManualResetEventSlim(false);
        var reactor = new Reactor(s);
        var r = reactor.Add(() =>
        {
            if (Interlocked.Increment(ref runs) == 2)
            {
                reactionContext = SynchronizationContext.Current;
                reactionCurrent = Scheduler.Current;
                reactionDone.Set();
            }
        });
        Harness.Barrier(s);

        r.Trigger(Ms(50));
        reactor.Queue(Ms(80), () =>
        {
            actionContext = SynchronizationContext.Current;
            actionCurrent = Scheduler.Current;
            actionDone.Set();
        });
        Harness.Wait(reactionDone.WaitHandle, "delayed reaction via Timer");
        Harness.Wait(actionDone.WaitHandle, "delayed action via Timer");
        Assert.Equal(2, runs);
        Assert.Same(loop.Context, reactionContext);
        Assert.Same(loop.Context, actionContext);
        Assert.Same(s, reactionCurrent);
        Assert.Same(s, actionCurrent);
    }

    [Fact(DisplayName = "circ-time-11 Real clock: short delay beats armed long")]
    public void RealClockShorterDelayIsNotHeldByAnArmedLongTimer()
    {
        using var loop = CircuitLoop.Start();
        var s = loop.Scheduler;
        using var shortDone = new ManualResetEventSlim(false);
        var longRan = 0;

        s.Queue(Long, () => Interlocked.Increment(ref longRan));
        s.Queue(Ms(50), () => shortDone.Set());
        Harness.Wait(shortDone.WaitHandle, "short delayed action behind a 60s timer");
        Assert.Equal(0, longRan);
    }

    [Fact(DisplayName = "circ-time-12 Real clock: trigger pulls delayed run")]
    public void RealClockTriggerRunsDelayedReactionNowAndKeepsOtherTimers()
    {
        using var loop = CircuitLoop.Start();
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

    [Fact(DisplayName = "circ-time-13 Shutdown races the armed real timer")]
    public void ShutdownWhileTheTimerKeepsWakingDropsDelayedWorkAndFinishes()
    {
        for (var i = 0; i < 20; i++)
        {
            using var loop = CircuitLoop.Start();
            var s = loop.Scheduler;
            var ran = 0;
            var reactor = new Reactor(s);
            var r = reactor.Add(() => Interlocked.Increment(ref ran));
            Harness.Barrier(s);
            var before = ran;

            // 1ms items keep the Timer firing on pool threads around the shutdown.
            for (var k = 0; k < 5; k++)
            {
                r.Trigger(Ms(1));
                s.Queue(Ms(1), () => Interlocked.Increment(ref ran));
            }
            s.Queue(Long, () => Interlocked.Increment(ref ran));

            s.Shutdown();
            s.WaitUntilFinished();
            Assert.True(s.IsFinished);

            var after = ran;
            s.Queue(Ms(1), () => Interlocked.Increment(ref ran));
            r.Trigger(Ms(1));
            reactor.Queue(Ms(1), () => Interlocked.Increment(ref ran));
            loop.Invoke(() => { }); // a later turn on the circuit loop
            Assert.Equal(after, ran);
            Assert.True(after >= before);
            ((IDisposable)s).Dispose(); // the circuit scope disposing again does nothing
            Assert.True(loop.Thread.IsAlive);
        }
    }

    [Fact(DisplayName = "circ-time-14 Dispose drops delayed, loop goes on")]
    public void ScopeDisposeDropsDelayedWorkAndDelayedCallsAfterIt()
    {
        using var loop = CircuitLoop.Start();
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

        ((IDisposable)s).Dispose(); // what the circuit's scope does
        s.WaitUntilFinished();

        // Delayed calls after the shutdown are ignored.
        s.Queue(Ms(1), () => Interlocked.Increment(ref ran));
        r.Trigger(Ms(1));
        loop.Invoke(() => { });
        Assert.Equal(before, ran);
        Assert.True(loop.Thread.IsAlive, "the circuit loop keeps running after the scheduler is disposed");
    }

    [Fact(DisplayName = "circ-time-15 Self-shutdown inside delayed work")]
    public void ShutdownFromInsideDelayedWorkFinishesAfterItReturns()
    {
        using var clock = new FakeClock();

        // Shutdown from a delayed reaction.
        using (var loop = CircuitLoop.Start())
        {
            var s = loop.Scheduler;
            Scheduler seen = null;
            SynchronizationContext context = null;
            var afterRan = 0;
            var armed = false;
            var r = new Reactor(s).Add(() =>
            {
                if (!armed) return;
                armed = false;
                s.Shutdown();
                seen = Scheduler.Current;
                context = SynchronizationContext.Current;
                s.Queue(() => Interlocked.Increment(ref afterRan));
            });
            Harness.Barrier(s);
            armed = true;
            r.Trigger(Ms(1000));
            Harness.Barrier(s);
            clock.Advance(1000);
            s.Queue(Long, () => { }); // makes the scheduler re-check; the reaction is due
            s.WaitUntilFinished();
            Assert.Same(s, seen);
            Assert.Same(loop.Context, context);
            Assert.Equal(0, afterRan);
        }

        // Shutdown from a delayed action, with other delayed work still armed.
        using (var loop = CircuitLoop.Start())
        {
            var s = loop.Scheduler;
            Scheduler seen = null;
            var afterRan = 0;
            s.Queue(Ms(1000), () =>
            {
                s.Shutdown();
                seen = Scheduler.Current;
                s.Queue(() => Interlocked.Increment(ref afterRan));
            });
            s.Queue(Long, () => Interlocked.Increment(ref afterRan));
            clock.Advance(1000);
            s.Queue(Long, () => { }); // makes the scheduler re-check; the action is due and shuts down
            s.WaitUntilFinished();
            Assert.Same(s, seen);
            Assert.Equal(0, afterRan);
        }
    }
    // ---- ES9: Shutdown inside a direct Execute with no pump pending ----

    [Fact(DisplayName = "circ-time-16 ES9 Shutdown inside direct Execute")]
    public void ShutdownInsideDirectExecuteOnTheCircuitLoopFinishes()
    {
        using var loop = CircuitLoop.Start();
        var s = loop.Scheduler;
        var runs = 0;
        var shutdown = false;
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

        // As AutoRender does: Execute straight from the circuit loop, outside any queued item.
        shutdown = true;
        loop.Invoke(() => s.Execute(r));
        Assert.Equal(2, Volatile.Read(ref runs));
        Assert.Same(s, seen);

        s.WaitUntilFinished();
        Assert.True(s.IsFinished);
    }
}
#endif
