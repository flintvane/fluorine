using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Xunit;

namespace Fluorine.Tests
{
    /// <summary>
    /// Timed runs on ThreadScheduler (semantics.md 16, semantics-cs.md 2.25-2.34 and 3.23).
    /// The tests use real delays with generous margins: a delay of 800 ms, checked "not yet" after 250 ms.
    /// </summary>
    public class TimedRunsTests : AcceptanceTest
    {
        static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(800);
        const int BeforeMs = 250;
        const int AfterMs = 3000;

        sealed class Counter
        {
            int _runs;
            readonly List<long> _times = new();
            readonly Stopwatch _clock = Stopwatch.StartNew();

            public void Ran()
            {
                lock (_times)
                {
                    _runs++;
                    _times.Add(_clock.ElapsedMilliseconds);
                }
            }

            public int Runs { get { lock (_times) return _runs; } }
            public long FirstRunAt { get { lock (_times) return _times.Count == 0 ? -1 : _times[0]; } }
            public long Elapsed => _clock.ElapsedMilliseconds;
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

        [Fact(DisplayName = "cs2.26 s16.7 Trigger(delay) runs after the delay, not before")]
        public void DelayedTriggerRunsAfterTheDelay()
        {
            var s = Harness.Create();
            var reactor = new Reactor(s);
            var c = new Counter();
            var reaction = reactor.Add(c.Ran);
            Harness.Barrier(s);
            Assert.Equal(1, c.Runs);

            reaction.Trigger(Delay);
            Thread.Sleep(BeforeMs);
            Assert.Equal(1, c.Runs);
            Assert.True(WaitFor(() => c.Runs == 2, AfterMs), "the delayed run did not happen");
            Assert.True(c.FirstRunAt >= 0);
            Thread.Sleep(300);
            Assert.Equal(2, c.Runs);
        }

        [Fact(DisplayName = "cs2.27 s16.7 an ordinary trigger moves a future start to now")]
        public void OrdinaryTriggerMovesFutureStartToNow()
        {
            var s = Harness.Create();
            var reactor = new Reactor(s);
            var c = new Counter();
            var reaction = reactor.Add(c.Ran);
            Harness.Barrier(s);

            reaction.Trigger(TimeSpan.FromSeconds(5));
            reaction.Trigger();
            Assert.True(WaitFor(() => c.Runs == 2, 2000), "the ordinary trigger did not move the run to now");
            Assert.True(c.Elapsed < 2000);
        }

        [Fact(DisplayName = "cs2.27 s16.7 a register write moves a future start to now")]
        public void RegisterWriteMovesFutureStartToNow()
        {
            var s = Harness.Create();
            var reactor = new Reactor(s);
            var reg = new Register<int>(0);
            var c = new Counter();
            var reaction = reactor.Add(() => { _ = reg.Value; c.Ran(); });
            Harness.Barrier(s);
            Assert.Equal(1, c.Runs);

            reaction.Trigger(TimeSpan.FromSeconds(5));
            reg.Value = 1;
            Assert.True(WaitFor(() => c.Runs == 2, 2000), "the register write did not move the run to now");
        }

        [Fact(DisplayName = "cs2.27 s16.8 the earliest of several future triggers wins")]
        public void EarliestFutureTriggerWins()
        {
            var s = Harness.Create();
            var reactor = new Reactor(s);
            var c = new Counter();
            var reaction = reactor.Add(c.Ran);
            Harness.Barrier(s);

            var sw = Stopwatch.StartNew();
            reaction.Trigger(TimeSpan.FromSeconds(5));
            reaction.Trigger(Delay);
            reaction.Trigger(TimeSpan.FromSeconds(8));
            Assert.True(WaitFor(() => c.Runs == 2, AfterMs), "the earliest future trigger did not run");
            Assert.True(sw.ElapsedMilliseconds < 3500, $"ran after {sw.ElapsedMilliseconds} ms");
            Thread.Sleep(200);
            Assert.Equal(2, c.Runs);
        }

        [Fact(DisplayName = "cs2.28-2.30 s16.3-16.6 Suspend holds a queued reaction; the longest suspension wins")]
        public void SuspendHoldsQueuedReactionAndLongestWins()
        {
            var s = Harness.Create();
            var reactor = new Reactor(s);
            var c = new Counter();
            var reaction = reactor.Add(c.Ran);
            Harness.Barrier(s);

            reaction.Suspend(Delay);
            reaction.Suspend(TimeSpan.FromMilliseconds(100)); // shorter: does not shorten
            reaction.Trigger();
            Thread.Sleep(BeforeMs);
            Assert.Equal(1, c.Runs);
            Assert.True(WaitFor(() => c.Runs == 2, AfterMs), "the suspended reaction did not run after the suspension");
            Thread.Sleep(200);
            Assert.Equal(2, c.Runs);
        }

        [Fact(DisplayName = "cs2.29 s16.4 suspending an unqueued reaction does not run it")]
        public void SuspendOfUnqueuedReactionDoesNotRunIt()
        {
            var s = Harness.Create();
            var reactor = new Reactor(s);
            var c = new Counter();
            var reaction = reactor.Add(c.Ran);
            Harness.Barrier(s);

            reaction.Suspend(TimeSpan.FromMilliseconds(200));
            Thread.Sleep(700);
            Harness.Barrier(s);
            Assert.Equal(1, c.Runs);

            // After the suspension ended, an ordinary trigger runs at once.
            reaction.Trigger();
            Assert.True(WaitFor(() => c.Runs == 2, 2000));
        }

        [Fact(DisplayName = "cs2.33 s16.10 Dispose clears the suspension")]
        public void DisposeClearsSuspension()
        {
            var s = Harness.Create();
            var reactor = new Reactor(s);
            var reg = new Register<int>(0);
            int runs = 0;
            var reaction = reactor.Add(() => { _ = reg.Value; Interlocked.Increment(ref runs); });
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));

            reaction.Suspend(TimeSpan.FromSeconds(10));
            reaction.Dispose();
            // The detaching run reads nothing, so it unsubscribes: a later write does not reach it,
            // and the detaching run itself is not counted as user code. Check that the reaction is
            // no longer queued behind the suspension by checking it detached promptly.
            Harness.Barrier(s);
            reg.Value = 1;
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));
            Assert.False(reaction._depsContains(reg), "the detaching run was held back by the suspension");
        }

        [Fact(DisplayName = "cs2.15 cs2.31 a trigger or suspension after disposal does nothing")]
        public void TriggerAfterDisposeDoesNothing()
        {
            var s = Harness.Create();
            var reactor = new Reactor(s);
            int runs = 0;
            var reaction = reactor.Add(() => Interlocked.Increment(ref runs));
            Harness.Barrier(s);
            reaction.Dispose();
            Harness.Barrier(s);
            int before = Volatile.Read(ref runs);

            reaction.Trigger();
            reaction.Trigger(TimeSpan.FromMilliseconds(50));
            reaction.Suspend(TimeSpan.FromMilliseconds(50));
            Thread.Sleep(300);
            Harness.Barrier(s);
            Assert.Equal(before, Volatile.Read(ref runs));
            Assert.Equal(1, before); // only the first run; the detaching run has a null lambda
        }

        [Fact(DisplayName = "cs3.23 s16.12 a delayed action waits for its delay")]
        public void DelayedActionWaitsForItsDelay()
        {
            var s = Harness.Create();
            var reactor = new Reactor(s);
            int a = 0, b = 0;
            var sw = Stopwatch.StartNew();
            s.Queue(Delay, () => Interlocked.Exchange(ref a, 1));
            reactor.Queue(Delay, () => Interlocked.Exchange(ref b, 1));
            Thread.Sleep(BeforeMs);
            Assert.Equal(0, Volatile.Read(ref a));
            Assert.Equal(0, Volatile.Read(ref b));
            Assert.True(WaitFor(() => Volatile.Read(ref a) == 1 && Volatile.Read(ref b) == 1, AfterMs));
            Assert.True(sw.ElapsedMilliseconds >= 700, $"ran after {sw.ElapsedMilliseconds} ms");
        }

        [Fact(DisplayName = "cs3.23 s16.12 a delayed action still waiting when shutdown begins does not run")]
        public void DelayedActionDroppedAtShutdown()
        {
            var s = Harness.Create();
            int ran = 0;
            s.Queue(TimeSpan.FromSeconds(5), () => Interlocked.Increment(ref ran));
            s.Shutdown();
            Thread.Sleep(200);
            Assert.Equal(0, Volatile.Read(ref ran));
        }

        [Fact(DisplayName = "cs3.3 immediate actions and reactions keep their arrival order (FIFO)")]
        public void ImmediateItemsStayFifo()
        {
            var s = Harness.Create();
            var reactor = new Reactor(s);
            var order = new List<string>();
            Reaction r1 = null, r2 = null;
            r1 = reactor.Add(() => { lock (order) order.Add("r1"); });
            r2 = reactor.Add(() => { lock (order) order.Add("r2"); });
            Harness.Barrier(s);
            lock (order) order.Clear();

            using (var gate = Harness.Gate(s))
            {
                s.Queue(() => { lock (order) order.Add("a1"); });
                r1.Trigger();
                reactor.Queue(() => { lock (order) order.Add("a2"); });
                r2.Trigger();
                s.Queue(() => { lock (order) order.Add("a3"); });
                r1.Trigger(); // already queued: coalesced, keeps its place
            }
            Harness.Barrier(s);
            lock (order)
                Assert.Equal(new[] { "a1", "r1", "a2", "r2", "a3" }, order);
        }

        [Fact(DisplayName = "s16.9 a reaction can set its next start during its run")]
        public void TriggerDuringRunSchedulesNextRun()
        {
            var s = Harness.Create();
            var reactor = new Reactor(s);
            int runs = 0;
            Reaction reaction = null;
            reaction = reactor.Add(() =>
            {
                if (Interlocked.Increment(ref runs) == 1)
                    reaction.Trigger(TimeSpan.FromMilliseconds(300));
            });
            Assert.True(WaitFor(() => Volatile.Read(ref runs) == 2, AfterMs), "the run scheduled during the first run did not happen");
            Thread.Sleep(500);
            Assert.Equal(2, Volatile.Read(ref runs));
        }
    }

    static class ReactionTestExtensions
    {
        public static bool _depsContains(this Reaction reaction, Register register)
        {
            var field = typeof(Reaction).GetField("_deps", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var deps = (System.Collections.IDictionary)field.GetValue(reaction);
            return deps.Contains(register);
        }
    }
}
