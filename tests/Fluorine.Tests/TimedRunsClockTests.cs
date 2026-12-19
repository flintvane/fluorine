using System;
using System.Collections.Generic;
using System.Threading;
using Xunit;

namespace Fluorine.Tests
{
    /// <summary>
    /// Deterministic clock-driven and adversarial tests for ThreadScheduler timed runs
    /// (semantics.md 16.1-16.12, semantics-cs.md 2.25-2.34, 3.23).
    /// </summary>
    public class TimedRunsClockTests : AcceptanceTest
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

        // ---- cs2.34 / s16.11: Inline Execute overriding timing ----

        [Fact(DisplayName = "cs2.34-01 s16.11 Execute overrides and clears suspension")]
        public void ExecuteOverridesAndClearsSuspension()
        {
            using var clock = new FakeClock();
            var s = Harness.Create();
            var reactor = new Reactor(s);
            int runs = 0;
            var r = reactor.Add(() => Interlocked.Increment(ref runs));
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));

            r.Suspend(TimeSpan.FromSeconds(10));
            s.Run(() => r.Execute());
            Assert.Equal(2, Volatile.Read(ref runs));

            // The old 10s suspension was cleared, so a new Trigger() runs immediately.
            r.Trigger();
            Harness.Barrier(s);
            Assert.Equal(3, Volatile.Read(ref runs));
        }

        [Fact(DisplayName = "cs2.34-02 s16.11 Execute cancels waiting future trigger")]
        public void ExecuteCancelsWaitingFutureTrigger()
        {
            using var clock = new FakeClock();
            var s = Harness.Create();
            var reactor = new Reactor(s);
            int runs = 0;
            var r = reactor.Add(() => Interlocked.Increment(ref runs));
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));

            r.Trigger(TimeSpan.FromSeconds(5));
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));

            s.Run(() => r.Execute());
            Assert.Equal(2, Volatile.Read(ref runs));

            // Advancing past the old future deadline must not trigger another run.
            clock.Advance(TimeSpan.FromSeconds(10));
            Harness.Barrier(s);
            Assert.Equal(2, Volatile.Read(ref runs));
        }

        [Fact(DisplayName = "cs2.34-03 s16.11 Execute keeps timing set during inline")]
        public void ExecuteKeepsTimingSetDuringInlineRun()
        {
            using var clock = new FakeClock();
            var s = Harness.Create();
            var reactor = new Reactor(s);
            int runs = 0;
            bool scheduleNext = false;
            Reaction r = null;
            r = reactor.Add(() =>
            {
                Interlocked.Increment(ref runs);
                if (scheduleNext)
                {
                    scheduleNext = false;
                    r.Trigger(TimeSpan.FromSeconds(3));
                    r.Suspend(TimeSpan.FromSeconds(6));
                }
            });
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));

            r.Suspend(TimeSpan.FromSeconds(20));
            r.Trigger(TimeSpan.FromSeconds(15));
            scheduleNext = true;
            s.Run(() => r.Execute());
            Assert.Equal(2, Volatile.Read(ref runs));

            // At +3s (future start), still held by the 6s suspension set inside Execute.
            clock.Advance(TimeSpan.FromSeconds(3));
            Harness.Barrier(s);
            Assert.Equal(2, Volatile.Read(ref runs));

            // At +5.999s, still held.
            clock.Advance(TimeSpan.FromMilliseconds(2999));
            Harness.Barrier(s);
            Assert.Equal(2, Volatile.Read(ref runs));

            // At +6s, runs once.
            clock.Advance(TimeSpan.FromMilliseconds(1));
            Harness.Barrier(s);
            Assert.Equal(3, Volatile.Read(ref runs));

            // Old 15s / 20s timing is gone: advancing past 20s causes no extra run.
            clock.Advance(TimeSpan.FromSeconds(20));
            Harness.Barrier(s);
            Assert.Equal(3, Volatile.Read(ref runs));
        }

        [Fact(DisplayName = "cs2.34-04 s16.11 Execute on disposed reaction runs none")]
        public void ExecuteOnDisposedSuspendedReactionRunsNothing()
        {
            using var clock = new FakeClock();
            var s = Harness.Create();
            var reactor = new Reactor(s);
            int runs = 0;
            var r = reactor.Add(() => Interlocked.Increment(ref runs));
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));

            using (Harness.Gate(s))
            {
                r.Suspend(TimeSpan.FromSeconds(10));
                r.Trigger(TimeSpan.FromSeconds(5));
                r.Dispose();
            }
            s.Run(() => r.Execute());
            clock.Advance(TimeSpan.FromSeconds(20));
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));
        }

        // ---- cs2.32 / s16.9: Reset at start of run & nested re-entry ----

        [Fact(DisplayName = "cs2.32-01 s16.9 Nested self re-entry keeps timing")]
        public void NestedSelfReentryDoesNotResetTiming()
        {
            using var clock = new FakeClock();
            var s = Harness.Create();
            var reactor = new Reactor(s);
            int runs = 0;
            bool doNest = false;
            Reaction r = null;
            r = reactor.Add(() =>
            {
                int n = Interlocked.Increment(ref runs);
                if (doNest)
                {
                    doNest = false;
                    r.Trigger(TimeSpan.FromSeconds(4));
                    r.Suspend(TimeSpan.FromSeconds(7));
                    using (Reaction.Pause())
                        r.Execute();
                }
            });
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));

            // 1) Outer run is a scheduled Run(r).
            doNest = true;
            r.Trigger();
            Harness.Barrier(s);
            Assert.Equal(3, Volatile.Read(ref runs)); // outer + nested

            clock.Advance(TimeSpan.FromMilliseconds(6999));
            Harness.Barrier(s);
            Assert.Equal(3, Volatile.Read(ref runs));

            clock.Advance(TimeSpan.FromMilliseconds(1));
            Harness.Barrier(s);
            Assert.Equal(4, Volatile.Read(ref runs));

            // 2) Outer run is an inline Execute().
            doNest = true;
            s.Run(() => r.Execute());
            Assert.Equal(6, Volatile.Read(ref runs)); // outer + nested

            clock.Advance(TimeSpan.FromMilliseconds(6999));
            Harness.Barrier(s);
            Assert.Equal(6, Volatile.Read(ref runs));

            clock.Advance(TimeSpan.FromMilliseconds(1));
            Harness.Barrier(s);
            Assert.Equal(7, Volatile.Read(ref runs));
        }

        [Fact(DisplayName = "cs2.32-02 s16.9 Mutual re-entry keeps outer timing")]
        public void MutualReentryKeepsOuterTimingAndClearsInner()
        {
            using var clock = new FakeClock();
            var s = Harness.Create();
            var reactor = new Reactor(s);
            int r1Runs = 0, r2Runs = 0;
            bool arm = false;
            bool r2CallsR1 = false;
            Reaction r1 = null, r2 = null;

            r1 = reactor.Add(() =>
            {
                Interlocked.Increment(ref r1Runs);
                if (arm)
                {
                    arm = false;
                    r1.Trigger(TimeSpan.FromSeconds(5));
                    r2CallsR1 = true;
                    using (Reaction.Pause())
                        r2.Execute();
                }
            });
            r2 = reactor.Add(() =>
            {
                Interlocked.Increment(ref r2Runs);
                if (r2CallsR1)
                {
                    r2CallsR1 = false;
                    using (Reaction.Pause())
                        r1.Execute();
                }
            });
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref r1Runs));
            Assert.Equal(1, Volatile.Read(ref r2Runs));

            // Give r2 a pre-existing future trigger; executing r2 from r1 should clear it.
            r2.Trigger(TimeSpan.FromSeconds(9));
            arm = true;
            r1.Trigger();
            Harness.Barrier(s);
            Assert.Equal(3, Volatile.Read(ref r1Runs)); // outer + re-entered
            Assert.Equal(2, Volatile.Read(ref r2Runs)); // executed inline from r1

            // At +5s, r1's future trigger (set before re-entry) fires.
            clock.Advance(TimeSpan.FromSeconds(5));
            Harness.Barrier(s);
            Assert.Equal(4, Volatile.Read(ref r1Runs));
            Assert.Equal(2, Volatile.Read(ref r2Runs));

            // At +10s, r2's pre-existing 9s trigger was cleared by Execute and does not fire.
            clock.Advance(TimeSpan.FromSeconds(5));
            Harness.Barrier(s);
            Assert.Equal(4, Volatile.Read(ref r1Runs));
            Assert.Equal(2, Volatile.Read(ref r2Runs));
        }

        [Fact(DisplayName = "cs2.32-03 s16.9 Suspend during run throttles next run")]
        public void SuspendDuringRunThrottlesNextRun()
        {
            using var clock = new FakeClock();
            var s = Harness.Create();
            var reactor = new Reactor(s);
            var reg = new Register<int>(0);
            int runs = 0;
            int lastSeen = -1;
            Reaction r = null;
            r = reactor.Add(() =>
            {
                lastSeen = reg.Value;
                if (Interlocked.Increment(ref runs) == 1)
                    r.Suspend(TimeSpan.FromSeconds(5));
            });
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));
            Assert.Equal(0, Volatile.Read(ref lastSeen));

            // Register write during the 5s suspension must wait until +5s.
            clock.Advance(TimeSpan.FromSeconds(1));
            reg.Value = 42;
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));

            clock.Advance(TimeSpan.FromMilliseconds(3999));
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));

            clock.Advance(TimeSpan.FromMilliseconds(1));
            Harness.Barrier(s);
            Assert.Equal(2, Volatile.Read(ref runs));
            Assert.Equal(42, Volatile.Read(ref lastSeen));
        }

        [Fact(DisplayName = "cs2.32-04 s16.8 Triggers during run coalesce to earliest")]
        public void TriggersDuringRunCoalesceToEarliest()
        {
            using var clock = new FakeClock();
            var s = Harness.Create();
            var reactor = new Reactor(s);
            int runs = 0;
            int mode = 0;
            Reaction r = null;
            r = reactor.Add(() =>
            {
                Interlocked.Increment(ref runs);
                int m = Interlocked.Exchange(ref mode, 0);
                if (m == 1) { r.Trigger(TimeSpan.FromSeconds(5)); r.Trigger(); }
                else if (m == 2) { r.Trigger(); r.Trigger(TimeSpan.FromSeconds(5)); }
                else if (m == 3) { r.Trigger(TimeSpan.FromSeconds(8)); r.Trigger(TimeSpan.FromSeconds(2)); r.Trigger(TimeSpan.FromSeconds(5)); }
            });
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));

            // Mode 1: delayed then immediate -> runs immediately (at same tick).
            mode = 1;
            r.Trigger();
            Harness.Barrier(s);
            Assert.Equal(3, Volatile.Read(ref runs));

            // Mode 2: immediate then delayed -> runs immediately.
            mode = 2;
            r.Trigger();
            Harness.Barrier(s);
            Assert.Equal(5, Volatile.Read(ref runs));

            // Mode 3: 8s, 2s, 5s -> runs once at +2s.
            mode = 3;
            r.Trigger();
            Harness.Barrier(s);
            Assert.Equal(6, Volatile.Read(ref runs));

            clock.Advance(TimeSpan.FromMilliseconds(1999));
            Harness.Barrier(s);
            Assert.Equal(6, Volatile.Read(ref runs));

            clock.Advance(TimeSpan.FromMilliseconds(1));
            Harness.Barrier(s);
            Assert.Equal(7, Volatile.Read(ref runs));

            clock.Advance(TimeSpan.FromSeconds(10));
            Harness.Barrier(s);
            Assert.Equal(7, Volatile.Read(ref runs));
        }

        // ---- cs2.28-2.30 / s16.3-16.6: Suspensions ----

        [Fact(DisplayName = "cs2.28-01 s16.3 Suspended reaction stays subscribed")]
        public void SuspendedReactionStaysSubscribedAndRunsOnEnd()
        {
            using var clock = new FakeClock();
            var s = Harness.Create();
            var reactor = new Reactor(s);
            var reg = new Register<int>(0);
            int runs = 0;
            int observed = -1;
            var r = reactor.Add(() =>
            {
                observed = reg.Value;
                Interlocked.Increment(ref runs);
            });
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));

            r.Suspend(TimeSpan.FromSeconds(5));
            clock.Advance(TimeSpan.FromSeconds(1));
            reg.Value = 1;
            clock.Advance(TimeSpan.FromSeconds(1));
            reg.Value = 2;
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));

            clock.Advance(TimeSpan.FromMilliseconds(2999));
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));

            clock.Advance(TimeSpan.FromMilliseconds(1));
            Harness.Barrier(s);
            Assert.Equal(2, Volatile.Read(ref runs));
            Assert.Equal(2, Volatile.Read(ref observed));
        }

        [Fact(DisplayName = "cs2.28-02 s16.3 Suspend holds already-queued reaction")]
        public void SuspendHoldsAlreadyQueuedReaction()
        {
            using var clock = new FakeClock();
            var s = Harness.Create();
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

            clock.Advance(TimeSpan.FromSeconds(5));
            Harness.Barrier(s);
            Assert.Equal(2, Volatile.Read(ref runs));
        }

        [Fact(DisplayName = "cs2.29-01 s16.5 Ended suspension is forgotten")]
        public void EndedSuspensionIsForgottenAndNextStartsFromNow()
        {
            using var clock = new FakeClock();
            var s = Harness.Create();
            var reactor = new Reactor(s);
            int runs = 0;
            var r = reactor.Add(() => Interlocked.Increment(ref runs));
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));

            r.Suspend(TimeSpan.FromSeconds(5));
            clock.Advance(TimeSpan.FromSeconds(6)); // suspension ended without being queued
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));

            // A new shorter suspension starts from now (+2s), not from the old one.
            r.Suspend(TimeSpan.FromSeconds(2));
            r.Trigger();
            clock.Advance(TimeSpan.FromMilliseconds(1999));
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));

            clock.Advance(TimeSpan.FromMilliseconds(1));
            Harness.Barrier(s);
            Assert.Equal(2, Volatile.Read(ref runs));
        }

        [Fact(DisplayName = "cs2.30-01 s16.5 Extending active suspension pushes end")]
        public void ExtendingActiveSuspensionPushesEndOut()
        {
            using var clock = new FakeClock();
            var s = Harness.Create();
            var reactor = new Reactor(s);
            int runs = 0;
            var r = reactor.Add(() => Interlocked.Increment(ref runs));
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));

            r.Suspend(TimeSpan.FromSeconds(5)); // until +5s
            r.Trigger();
            clock.Advance(TimeSpan.FromSeconds(2)); // now +2s
            r.Suspend(TimeSpan.FromSeconds(1)); // until +3s -> shorter, ignored
            r.Suspend(TimeSpan.FromSeconds(8)); // until +10s -> longer, wins
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));

            clock.Advance(TimeSpan.FromSeconds(3)); // now +5s (old end)
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));

            clock.Advance(TimeSpan.FromMilliseconds(4999)); // now +9.999s
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));

            clock.Advance(TimeSpan.FromMilliseconds(1)); // now +10s
            Harness.Barrier(s);
            Assert.Equal(2, Volatile.Read(ref runs));
        }

        // ---- cs2.26-2.27 / s16.6-16.8: Future triggers & suspension combined ----

        [Fact(DisplayName = "cs2.26-01 s16.7 Exact boundary for Trigger(delay)")]
        public void FutureTriggerRespectsExactDeadline()
        {
            using var clock = new FakeClock();
            var s = Harness.Create();
            var reactor = new Reactor(s);
            int runs = 0;
            var r = reactor.Add(() => Interlocked.Increment(ref runs));
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));

            r.Trigger(TimeSpan.FromSeconds(5));
            clock.Advance(TimeSpan.FromMilliseconds(4999));
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));

            clock.Advance(TimeSpan.FromMilliseconds(1));
            Harness.Barrier(s);
            Assert.Equal(2, Volatile.Read(ref runs));
        }

        [Fact(DisplayName = "cs2.27-01 s16.6 Trigger during suspension waits for end")]
        public void OrdinaryTriggerAndRegisterWriteStillRespectSuspension()
        {
            using var clock = new FakeClock();
            var s = Harness.Create();
            var reactor = new Reactor(s);
            var reg = new Register<int>(0);
            int runs = 0;
            var r = reactor.Add(() => { _ = reg.Value; Interlocked.Increment(ref runs); });
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));

            // Future start at +10s, suspended until +5s.
            r.Trigger(TimeSpan.FromSeconds(10));
            r.Suspend(TimeSpan.FromSeconds(5));

            // Ordinary trigger pulls StartAt to now, so EffectiveStart becomes +5s (not now, not +10s).
            r.Trigger();
            clock.Advance(TimeSpan.FromMilliseconds(4999));
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));

            clock.Advance(TimeSpan.FromMilliseconds(1));
            Harness.Barrier(s);
            Assert.Equal(2, Volatile.Read(ref runs));

            // Same check with a register write.
            r.Trigger(TimeSpan.FromSeconds(10));
            r.Suspend(TimeSpan.FromSeconds(5));
            reg.Value = 1;
            clock.Advance(TimeSpan.FromMilliseconds(4999));
            Harness.Barrier(s);
            Assert.Equal(2, Volatile.Read(ref runs));

            clock.Advance(TimeSpan.FromMilliseconds(1));
            Harness.Barrier(s);
            Assert.Equal(3, Volatile.Read(ref runs));
        }

        [Fact(DisplayName = "cs2.27-02 s16.6 Future start and suspension take later")]
        public void FutureTriggerAndSuspensionWaitForLaterOfBoth()
        {
            using var clock = new FakeClock();
            var s = Harness.Create();
            var reactor = new Reactor(s);
            int runs = 0;
            var r = reactor.Add(() => Interlocked.Increment(ref runs));
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));

            // Case A: future start (+10s) later than suspension (+4s) -> runs at +10s.
            r.Suspend(TimeSpan.FromSeconds(4));
            r.Trigger(TimeSpan.FromSeconds(10));
            clock.Advance(TimeSpan.FromSeconds(4));
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));
            clock.Advance(TimeSpan.FromSeconds(6));
            Harness.Barrier(s);
            Assert.Equal(2, Volatile.Read(ref runs));

            // Case B: suspension (+10s) later than future start (+4s) -> runs at +10s.
            r.Trigger(TimeSpan.FromSeconds(4));
            r.Suspend(TimeSpan.FromSeconds(10));
            clock.Advance(TimeSpan.FromSeconds(4));
            Harness.Barrier(s);
            Assert.Equal(2, Volatile.Read(ref runs));
            clock.Advance(TimeSpan.FromSeconds(6));
            Harness.Barrier(s);
            Assert.Equal(3, Volatile.Read(ref runs));
        }

        // ---- cs2.33 / s16.10: Disposal and shutdown ----

        [Fact(DisplayName = "cs2.33-01 s16.10 Dispose detaches delayed reaction now")]
        public void DisposeDetachesDelayedReactionImmediately()
        {
            using var clock = new FakeClock();
            var s = Harness.Create();
            var reactor = new Reactor(s);
            var reg = new Register<int>(0);
            int runs = 0;
            var r = reactor.Add(() => { _ = reg.Value; Interlocked.Increment(ref runs); });
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));

            r.Trigger(TimeSpan.FromSeconds(30));
            r.Dispose();
            Harness.Barrier(s); // detaching run completes immediately at t=0

            // Writing the register or advancing past 30s must not run the lambda.
            reg.Value = 1;
            clock.Advance(TimeSpan.FromSeconds(35));
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref runs));
        }

        [DebugOnlyFact(DisplayName = "cs2.33-02 s16.10 Post-Dispose Suspend ignored on detach")]
        public void PostDisposeSuspendAndTriggerDoNotDelayDetach()
        {
            using var clock = new FakeClock();
            var s = Harness.Create();
            var reg = new Register<int>(0);
            int[] runs = { 0 };

            static WeakReference CreateAndDispose(ThreadScheduler s, Register<int> reg, int[] runs)
            {
                var reactor = new Reactor(s, keepAlive: false);
                var r = reactor.Add(() => { _ = reg.Value; Interlocked.Increment(ref runs[0]); });
                Harness.Barrier(s);
                Assert.Equal(1, Volatile.Read(ref runs[0]));

                using (Harness.Gate(s))
                {
                    r.Dispose();
                    r.Suspend(TimeSpan.FromSeconds(30));
                    r.Trigger(TimeSpan.FromSeconds(30));
                    r.Trigger();
                }
                // Detaching run must complete immediately without advancing the clock.
                Harness.Barrier(s);
                return new WeakReference(r);
            }

            var weakR = CreateAndDispose(s, reg, runs);
            for (int i = 0; i < 5 && weakR.IsAlive; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }
            GC.KeepAlive(reg);
            Assert.False(weakR.IsAlive, "post-Dispose Suspend held back detachment from reg");
            Assert.Equal(1, Volatile.Read(ref runs[0]));
        }

        [Fact(DisplayName = "cs2.33-03 s16.10 Shutdown drops delayed and suspended")]
        public void ShutdownDropsDelayedAndSuspendedReactionsPromptly()
        {
            using var clock = new FakeClock();
            var s = Harness.Create();
            var reactor = new Reactor(s);
            int runs1 = 0, runs2 = 0;
            var r1 = reactor.Add(() => Interlocked.Increment(ref runs1));
            var r2 = reactor.Add(() => Interlocked.Increment(ref runs2));
            Harness.Barrier(s);

            r1.Trigger(TimeSpan.FromSeconds(60));
            r2.Suspend(TimeSpan.FromSeconds(60));
            r2.Trigger();

            AssertPromptShutdown();

            // Calls after shutdown do nothing and throw nothing.
            r1.Trigger(TimeSpan.FromMilliseconds(10));
            r2.Suspend(TimeSpan.FromMilliseconds(10));
            Assert.Equal(1, Volatile.Read(ref runs1));
            Assert.Equal(1, Volatile.Read(ref runs2));
        }

        // ---- cs3.23 / s16.12: Delayed actions ----

        [Fact(DisplayName = "cs3.23-01 s16.12 Delayed actions: deadline then FIFO")]
        public void DelayedActionsRunInDeadlineOrderAndFifoOnTie()
        {
            using var clock = new FakeClock();
            var s = Harness.Create();
            var reactor = new Reactor(s);
            var log = new List<string>();

            s.Queue(TimeSpan.FromSeconds(5), () => { lock (log) log.Add("5s"); });
            reactor.Queue(TimeSpan.FromSeconds(2), () => { lock (log) log.Add("2s-a"); });
            s.Queue(TimeSpan.FromSeconds(2), () => { lock (log) log.Add("2s-b"); });
            reactor.Queue(TimeSpan.FromSeconds(1), () => { lock (log) log.Add("1s"); });

            Harness.Barrier(s);
            lock (log) Assert.Empty(log);

            clock.Advance(TimeSpan.FromSeconds(1));
            Harness.Barrier(s);
            lock (log) Assert.Equal(new[] { "1s" }, log);

            clock.Advance(TimeSpan.FromSeconds(1));
            Harness.Barrier(s);
            lock (log) Assert.Equal(new[] { "1s", "2s-a", "2s-b" }, log);

            clock.Advance(TimeSpan.FromSeconds(3));
            Harness.Barrier(s);
            lock (log) Assert.Equal(new[] { "1s", "2s-a", "2s-b", "5s" }, log);
        }

        [Fact(DisplayName = "cs3.23-02 s16.12 Immediate beats delayed; chained delays")]
        public void ImmediateActionBeatsDelayedAndChainedDelayedWaits()
        {
            using var clock = new FakeClock();
            var s = Harness.Create();
            var reactor = new Reactor(s);
            var log = new List<string>();

            s.Queue(TimeSpan.FromSeconds(3), () =>
            {
                lock (log) log.Add("d1");
                reactor.Queue(TimeSpan.FromSeconds(4), () => { lock (log) log.Add("d2"); });
            });
            s.Queue(() => { lock (log) log.Add("imm"); });

            Harness.Barrier(s);
            lock (log) Assert.Equal(new[] { "imm" }, log);

            clock.Advance(TimeSpan.FromSeconds(3));
            Harness.Barrier(s);
            lock (log) Assert.Equal(new[] { "imm", "d1" }, log);

            clock.Advance(TimeSpan.FromMilliseconds(3999));
            Harness.Barrier(s);
            lock (log) Assert.Equal(new[] { "imm", "d1" }, log);

            clock.Advance(TimeSpan.FromMilliseconds(1));
            Harness.Barrier(s);
            lock (log) Assert.Equal(new[] { "imm", "d1", "d2" }, log);
        }

        [Fact(DisplayName = "cs3.23-03 s16.12 Disposed reactor and null delayed action")]
        public void DelayedActionOnDisposedReactorShutdownAndNullAreIgnored()
        {
            using var clock = new FakeClock();
            var s = Harness.Create();
            var reactor = new Reactor(s);
            int ran = 0;

            s.Queue(TimeSpan.FromSeconds(1), null);
            reactor.Queue(TimeSpan.FromSeconds(1), null);

            reactor.Dispose();
            reactor.Queue(TimeSpan.FromSeconds(1), () => Interlocked.Increment(ref ran));

            clock.Advance(TimeSpan.FromSeconds(5));
            Harness.Barrier(s);
            Assert.Equal(0, Volatile.Read(ref ran));

            AssertPromptShutdown();
            s.Queue(TimeSpan.FromMilliseconds(10), () => Interlocked.Increment(ref ran));
            Assert.Equal(0, Volatile.Read(ref ran));
        }

        [Fact(DisplayName = "cs3.23-04 s16.12 Delayed action logs error; not recording")]
        public void DelayedActionLogsExceptionAndDoesNotRecordReads()
        {
            using var clock = new FakeClock();
            var s = Harness.Create();
            var reg = new Register<int>(7);
            var logged = new List<Exception>();
            void Handler(Exception ex) { lock (logged) logged.Add(ex); }

            Reaction currentInAction = null;
            bool recordingInAction = true;
            int afterRan = 0;

            Reactive.UnhandledException += Handler;
            try
            {
                s.Queue(TimeSpan.FromSeconds(2), () =>
                {
                    currentInAction = Reaction.Current;
                    recordingInAction = Reaction.IsRecording;
                    _ = reg.Value;
                    throw new InvalidOperationException("boom");
                });
                s.Queue(TimeSpan.FromSeconds(3), () => Interlocked.Increment(ref afterRan));

                clock.Advance(TimeSpan.FromSeconds(2));
                Harness.Barrier(s);
                Assert.Null(currentInAction);
                Assert.False(recordingInAction);
                lock (logged)
                {
                    Assert.Single(logged);
                    Assert.IsType<InvalidOperationException>(logged[0]);
                }

                // Loop kept running and executes the next delayed action.
                clock.Advance(TimeSpan.FromSeconds(1));
                Harness.Barrier(s);
                Assert.Equal(1, Volatile.Read(ref afterRan));
            }
            finally
            {
                Reactive.UnhandledException -= Handler;
            }
        }

        [Fact(DisplayName = "cs3.23-05 s16.12 Shutdown drops delayed reactor action")]
        public void ShutdownDropsDelayedReactorActionPromptly()
        {
            using var clock = new FakeClock();
            var s = Harness.Create();
            var reactor = new Reactor(s);
            int ran = 0;

            s.Queue(TimeSpan.FromSeconds(60), () => Interlocked.Increment(ref ran));
            reactor.Queue(TimeSpan.FromSeconds(60), () => Interlocked.Increment(ref ran));

            AssertPromptShutdown();
            Assert.Equal(0, Volatile.Read(ref ran));
        }

        // ---- Concurrency edge cases ----

        [Fact(DisplayName = "cs2.31-01 s16.3-16.8 Concurrent timing calls converge")]
        public void ConcurrentTimingCallsFromMultipleThreadsConverge()
        {
            using var clock = new FakeClock();
            var s = Harness.Create();
            var reactor = new Reactor(s);
            var reg = new Register<int>(0);
            var errors = new List<Exception>();
            void Handler(Exception ex) { lock (errors) errors.Add(ex); }

            int observed = 0;
            var r = reactor.Add(() => Volatile.Write(ref observed, reg.Value));
            Harness.Barrier(s);

            Reactive.UnhandledException += Handler;
            try
            {
                const int workers = 4;
                const int iters = 200;
                var start = new ManualResetEventSlim(false);
                var threads = new Thread[workers];
                for (int w = 0; w < workers; w++)
                {
                    int id = w;
                    threads[w] = new Thread(() =>
                    {
                        start.Wait();
                        for (int i = 0; i < iters; i++)
                        {
                            switch ((id + i) % 4)
                            {
                                case 0: r.Trigger(TimeSpan.FromMilliseconds(50 + (i % 100))); break;
                                case 1: r.Suspend(TimeSpan.FromMilliseconds(20 + (i % 80))); break;
                                case 2: r.Trigger(); break;
                                case 3: reg.Value = (id * iters) + i + 1; break;
                            }
                            if ((i & 7) == 0)
                                clock.Advance(10);
                        }
                    });
                    threads[w].Start();
                }

                start.Set();
                foreach (var t in threads) t.Join();

                // Set a final sentinel value and advance well past any pending delay/suspension.
                reg.Value = 999_999;
                clock.Advance(TimeSpan.FromSeconds(10));
                Harness.Barrier(s);

                Assert.Equal(999_999, Volatile.Read(ref observed));
                lock (errors) Assert.Empty(errors);
            }
            finally
            {
                Reactive.UnhandledException -= Handler;
            }
        }

        [Fact(DisplayName = "cs2.33-04 s16.10 Shutdown racing with timed calls")]
        public void ShutdownRacingWithConcurrentTimedCallsIsClean()
        {
            using var clock = new FakeClock();
            var errors = new List<Exception>();
            void Handler(Exception ex) { lock (errors) errors.Add(ex); }

            Reactive.UnhandledException += Handler;
            try
            {
                for (int round = 0; round < 10; round++)
                {
                    var s = Harness.Create();
                    var reactor = new Reactor(s);
                    var r = reactor.Add(() => { });
                    Harness.Barrier(s);

                    var start = new ManualResetEventSlim(false);
                    var t1 = new Thread(() =>
                    {
                        start.Wait();
                        for (int i = 0; i < 100; i++)
                        {
                            r.Trigger(TimeSpan.FromMilliseconds(50));
                            r.Suspend(TimeSpan.FromMilliseconds(50));
                            s.Queue(TimeSpan.FromMilliseconds(50), () => { });
                            reactor.Queue(TimeSpan.FromMilliseconds(50), () => { });
                        }
                    });
                    var t2 = new Thread(() =>
                    {
                        start.Wait();
                        s.Shutdown();
                    });

                    t1.Start();
                    t2.Start();
                    start.Set();
                    t1.Join();
                    t2.Join();

                    AssertPromptShutdown();
                }

                lock (errors) Assert.Empty(errors);
            }
            finally
            {
                Reactive.UnhandledException -= Handler;
            }
        }

        [Fact(DisplayName = "cs2.33-05 s16.10 Self-dispose and Reactor.Dispose clear")]
        public void SelfDisposeAndReactorDisposeClearPendingTiming()
        {
            using var clock = new FakeClock();
            var s = Harness.Create();
            var reactor = new Reactor(s);
            int selfRuns = 0, otherRuns = 0;
            bool armSelfDispose = false;
            Reaction self = null;
            self = reactor.Add(() =>
            {
                Interlocked.Increment(ref selfRuns);
                if (armSelfDispose)
                {
                    armSelfDispose = false;
                    self.Trigger(TimeSpan.FromSeconds(10));
                    self.Suspend(TimeSpan.FromSeconds(20));
                    self.Dispose();
                }
            });
            var other = reactor.Add(() => Interlocked.Increment(ref otherRuns));
            Harness.Barrier(s);
            Assert.Equal(1, Volatile.Read(ref selfRuns));
            Assert.Equal(1, Volatile.Read(ref otherRuns));

            armSelfDispose = true;
            self.Trigger();
            Harness.Barrier(s);
            Assert.Equal(2, Volatile.Read(ref selfRuns));

            other.Suspend(TimeSpan.FromSeconds(20));
            other.Trigger(TimeSpan.FromSeconds(10));
            reactor.Dispose();
            Harness.Barrier(s);

            clock.Advance(TimeSpan.FromSeconds(30));
            Harness.Barrier(s);
            Assert.Equal(2, Volatile.Read(ref selfRuns));
            Assert.Equal(1, Volatile.Read(ref otherRuns));
        }

        [Fact(DisplayName = "cs3.23-06 s16.12 Delays over 25 days do not overflow")]
        public void DelaysExceedingIntMaxMsDoNotOverflowAndWakePromptly()
        {
            using var clock = new FakeClock();
            var s = Harness.Create();
            var reactor = new Reactor(s);
            int reactionRuns = 0, actionRuns = 0;
            var errors = new List<Exception>();
            void Handler(Exception ex) { lock (errors) errors.Add(ex); }

            Reactive.UnhandledException += Handler;
            try
            {
                var r = reactor.Add(() => Interlocked.Increment(ref reactionRuns));
                Harness.Barrier(s);

                var oneYear = TimeSpan.FromDays(365); // > int.MaxValue ms (~24.85 days)
                r.Trigger(oneYear);
                s.Queue(oneYear, () => Interlocked.Increment(ref actionRuns));

                // Immediate work still runs promptly while the scheduler waits on a >int.MaxValue ms item.
                Harness.Barrier(s);
                Assert.Equal(1, Volatile.Read(ref reactionRuns));
                Assert.Equal(0, Volatile.Read(ref actionRuns));

                clock.Advance(oneYear);
                Harness.Barrier(s);
                Assert.Equal(2, Volatile.Read(ref reactionRuns));
                Assert.Equal(1, Volatile.Read(ref actionRuns));
                lock (errors) Assert.Empty(errors);
            }
            finally
            {
                Reactive.UnhandledException -= Handler;
            }
        }

        [Fact(DisplayName = "cs3.23-07 s16.12 Real clock wakes early for shorter work")]
        public void RealClockWakesEarlyForImmediateWorkAndShutdown()
        {
            var s = Harness.Create();
            int delayedRan = 0;
            var done = new ManualResetEventSlim(false);

            s.Queue(TimeSpan.FromSeconds(60), () => Interlocked.Increment(ref delayedRan));
            s.Queue(() => done.Set());
            WaitUntil.Event(done, "immediate action behind 60s delayed action");

            AssertPromptShutdown();
            Assert.Equal(0, Volatile.Read(ref delayedRan));
        }
    }
}
