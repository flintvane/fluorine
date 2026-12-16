using System;
using System.Collections.Generic;
using System.Threading;
using Xunit;

namespace Fluorine
{
    /// <summary>
    /// Reaction.Execute: inline execution (semantics.md 10.5-10.12, semantics-cs.md 3.19-3.22).
    /// Most tests use a ManualScheduler, whose thread is the test thread, so the test can call
    /// Execute on the scheduler's own thread and pump the queue by hand.
    /// </summary>
    public class ExecuteTests : AcceptanceTest
    {
        static void ShutdownManual(ManualScheduler s)
        {
            s.Shutdown();
            Assert.Null(Scheduler.Current);
        }

        // ---- cs3.19 / s10.5: runs inline on the scheduler's own thread ----

        [Fact(DisplayName = "cs3.19-01 s10.5-01 Execute runs inline, returns after run")]
        public void Rule_3_19_01_ExecuteRunsInlineAndReturnsAfterTheRun()
        {
            var s = new ManualScheduler();
            try
            {
                int runs = 0;
                var r = new Reactor(s).Add(() => runs++);
                s.Pump();
                Assert.Equal(1, runs);
                r.Execute();
                Assert.Equal(2, runs);
            }
            finally
            {
                ShutdownManual(s);
            }
        }

        [Fact(DisplayName = "cs3.19-02 s10.7-01 Execute in paused reaction runs inline")]
        public void Rule_3_19_02_ExecuteInsidePausedReactionRunsInline()
        {
            var s = new ManualScheduler();
            try
            {
                var reactor = new Reactor(s);
                int innerRuns = 0;
                var inner = reactor.Add(() => innerRuns++);
                int innerRunsAfterExecute = -1;
                int innerRunsBefore = -1;
                bool done = false;
                reactor.Add(() =>
                {
                    if (done)
                        return;
                    done = true;
                    innerRunsBefore = innerRuns;
                    Reaction.Pause(() =>
                    {
                        inner.Execute();
                        innerRunsAfterExecute = innerRuns;
                    });
                });
                s.Pump();
                Assert.Equal(1, innerRunsBefore);
                Assert.Equal(2, innerRunsAfterExecute);
                Assert.Equal(2, innerRuns);
                s.Pump();
                Assert.Equal(2, innerRuns);
            }
            finally
            {
                ShutdownManual(s);
            }
        }

        // ---- cs3.20 / s10.6 / s10.7: refused ----

        [Fact(DisplayName = "cs3.20-01 s10.7-02 Execute refused while recording")]
        public void Rule_3_20_01_ExecuteWhileRecordingIsRefused()
        {
            var s = new ManualScheduler();
            try
            {
                using var log = new Log();
                var reactor = new Reactor(s);
                int targetRuns = 0;
                var target = reactor.Add(() => targetRuns++);
                Exception caught = null;
                int targetRunsAfter = -1;
                bool done = false;
                reactor.Add(() =>
                {
                    if (done)
                        return;
                    done = true;
                    caught = Record.Exception(() => target.Execute());
                    targetRunsAfter = targetRuns;
                });
                s.Pump();
                Assert.Equal(1, targetRuns);
                Assert.IsType<ReactiveException>(caught);
                Assert.Equal(1, targetRunsAfter);
                s.Pump();
                Assert.Equal(1, targetRuns);
                Assert.Equal(0, log.Count);
            }
            finally
            {
                ShutdownManual(s);
            }
        }

        [Fact(DisplayName = "cs3.20-02 s10.6-01 Execute off the logical thread refused")]
        public void Rule_3_20_02_ExecuteOffTheLogicalThreadIsRefused()
        {
            var s = Harness.Create();
            int runs = 0;
            var r = new Reactor(s).Add(() => runs++);
            Harness.Barrier(s);
            Assert.Equal(1, runs);
            var ex = Record.Exception(() => r.Execute());
            Assert.IsType<ReactiveException>(ex);
            Harness.Barrier(s);
            Assert.Equal(1, runs);
        }

        [Fact(DisplayName = "cs3.20-03 Execute after shutdown began ignored")]
        public void Rule_3_20_03_ExecuteAfterShutdownBeganIsIgnored()
        {
            using var log = new Log();
            var s = Harness.Create();
            int runs = 0;
            var r = new Reactor(s).Add(() => runs++);
            Harness.Barrier(s);
            Assert.Equal(1, runs);
            var entered = new ManualResetEventSlim(false);
            var release = new ManualResetEventSlim(false);
            Exception ex = new InvalidOperationException("not called");
            int runsAfter = -1;
            bool finishing = false;
            Thread thread = null;
            s.Queue(() =>
            {
                thread = Thread.CurrentThread;
                entered.Set();
                release.Wait();
                finishing = s.IsFinishing;
                ex = Record.Exception(() => r.Execute());
                runsAfter = runs;
            });
            entered.Wait();
            s.Shutdown();
            log.Clear();
            release.Set();
            thread.Join();
            Assert.True(finishing);
            Assert.Null(ex);
            Assert.Equal(1, runsAfter);
            Assert.Equal(0, log.Count);
        }

        // ---- cs3.21: the logical thread of a pooled scheduler ----

        [Fact(DisplayName = "cs3.21-01 Pooled: Execute in its item runs inline")]
        public void Rule_3_21_01_PooledExecuteInsideItsItemRunsInline()
        {
            var s = PooledScheduler.CreateNew("cs3.21-01");
            try
            {
                int runs = 0;
                var r = new Reactor(s).Add(() => runs++);
                PooledSupport.Barrier(s);
                Assert.Equal(1, runs);
                int runsAfterExecute = -1;
                Exception ex = null;
                s.Queue(() =>
                {
                    ex = Record.Exception(() => r.Execute());
                    runsAfterExecute = runs;
                });
                PooledSupport.Barrier(s);
                Assert.Null(ex);
                Assert.Equal(2, runsAfterExecute);
            }
            finally
            {
                s.Shutdown();
            }
        }

        [Fact(DisplayName = "cs3.21-02 Pooled: Execute outside items refused")]
        public void Rule_3_21_02_PooledExecuteOutsideItsItemsIsRefused()
        {
            var s = PooledScheduler.CreateNew("cs3.21-02");
            try
            {
                int runs = 0;
                var r = new Reactor(s).Add(() => runs++);
                PooledSupport.Barrier(s);
                Assert.Equal(1, runs);
                var ex = Record.Exception(() => r.Execute());
                Assert.IsType<ReactiveException>(ex);
                PooledSupport.Barrier(s);
                Assert.Equal(1, runs);
            }
            finally
            {
                s.Shutdown();
            }
        }

        // ---- cs3.22 / s10.9: Current and the outer state ----

        [Fact(DisplayName = "cs3.22-01 Current in inline run, restored after")]
        public void Rule_3_22_01_CurrentDuringInlineRunAndRestoredAfterwards()
        {
            var s = new ManualScheduler();
            try
            {
                Scheduler seenScheduler = null;
                Reaction seenReaction = null;
                bool seenRecording = false;
                Reaction r = null;
                r = new Reactor(s).Add(() =>
                {
                    seenScheduler = Scheduler.Current;
                    seenReaction = Reaction.Current;
                    seenRecording = Reaction.IsRecording;
                });
                s.Pump();
                r.Execute();
                Assert.Same(s, seenScheduler);
                Assert.Same(r, seenReaction);
                Assert.True(seenRecording);
                Assert.Same(s, Scheduler.Current);
                Assert.Null(Reaction.Current);
            }
            finally
            {
                ShutdownManual(s);
            }
        }

        [Fact(DisplayName = "cs3.22-02 s10.9-01 Outer reaction and pause restored after")]
        public void Rule_3_22_02_OuterReactionAndPauseRestoredAfterInlineRun()
        {
            var s = new ManualScheduler();
            try
            {
                var reactor = new Reactor(s);
                var inner = reactor.Add(() => { });
                Reaction outer = null;
                Reaction currentAfterInner = null;
                bool recordingAfterInner = true;
                bool done = false;
                outer = reactor.Add(() =>
                {
                    if (done)
                        return;
                    done = true;
                    Reaction.Pause(() =>
                    {
                        inner.Execute();
                        currentAfterInner = Reaction.Current;
                        recordingAfterInner = Reaction.IsRecording;
                    });
                });
                s.Pump();
                Assert.Same(outer, currentAfterInner);
                Assert.False(recordingAfterInner);
            }
            finally
            {
                ShutdownManual(s);
            }
        }

        [Fact(DisplayName = "cs3.22-03 s10.9-02 Outer state restored after inner throws")]
        public void Rule_3_22_03_OuterStateRestoredAfterInnerException()
        {
            var s = new ManualScheduler();
            try
            {
                using var log = new Log();
                var reactor = new Reactor(s);
                bool armed = false;
                var inner = reactor.Add(() =>
                {
                    if (armed)
                        throw new InvalidOperationException("cs3.22-03");
                });
                s.Pump();
                log.Clear();
                Reaction outer = null;
                Reaction currentAfterInner = null;
                bool recordingAfterInner = true;
                Exception ex = new InvalidOperationException("not called");
                bool done = false;
                outer = reactor.Add(() =>
                {
                    if (done)
                        return;
                    done = true;
                    armed = true;
                    Reaction.Pause(() =>
                    {
                        ex = Record.Exception(() => inner.Execute());
                        currentAfterInner = Reaction.Current;
                        recordingAfterInner = Reaction.IsRecording;
                    });
                });
                s.Pump();
                Assert.Null(ex);
                Assert.Same(outer, currentAfterInner);
                Assert.False(recordingAfterInner);
                Assert.Single(log.Snapshot());
            }
            finally
            {
                ShutdownManual(s);
            }
        }

        [Fact(DisplayName = "s10.9-03 Paused outer: inline run starts unpaused")]
        public void Rule_10_9_03_InlineRunInsidePausedReactionStartsUnpaused()
        {
            var s = new ManualScheduler();
            try
            {
                var reg = new Register<int>(0);
                var reactor = new Reactor(s);
                Reaction inner = null;
                int innerRuns = 0;
                bool readInInner = false;
                bool innerRecording = false;
                inner = reactor.Add(() =>
                {
                    innerRuns++;
                    if (readInInner)
                    {
                        innerRecording = Reaction.IsRecording;
                        var unused = reg.Value;
                    }
                });
                bool done = false;
                reactor.Add(() =>
                {
                    if (done)
                        return;
                    done = true;
                    Reaction.Pause(() =>
                    {
                        readInInner = true;
                        inner.Execute();
                    });
                });
                s.Pump();
                Assert.Equal(2, innerRuns);
                Assert.True(innerRecording);
                reg.Value = 1;
                s.Pump();
                Assert.Equal(3, innerRuns);
            }
            finally
            {
                ShutdownManual(s);
            }
        }

        // ---- s10.8: an inline run is an ordinary run ----

        [Fact(DisplayName = "s10.8-01 Inline run records reads, writes trigger")]
        public void Rule_10_8_01_InlineRunRecordsReadsAndItsWritesTrigger()
        {
            var s = new ManualScheduler();
            try
            {
                var source = new Register<int>(0);
                var target = new Register<int>(0);
                int runs = 0;
                bool readSource = false;
                var r = new Reactor(s).Add(() =>
                {
                    runs++;
                    if (readSource)
                    {
                        var unused = source.Value;
                        target.Value = 42;
                    }
                });
                int targetRuns = 0;
                new Reactor(s).Add(() =>
                {
                    targetRuns++;
                    var unused = target.Value;
                });
                s.Pump();
                Assert.Equal(1, runs);
                Assert.Equal(1, targetRuns);

                readSource = true;
                r.Execute();
                Assert.Equal(2, runs);
                s.Pump();
                Assert.Equal(2, targetRuns);

                source.Value = 1;
                s.Pump();
                Assert.Equal(3, runs);
            }
            finally
            {
                ShutdownManual(s);
            }
        }

        [Fact(DisplayName = "s10.8-02 Inline exception logged, not to caller")]
        public void Rule_10_8_02_ExceptionFromInlineRunIsLoggedNotThrown()
        {
            var s = new ManualScheduler();
            try
            {
                using var log = new Log();
                bool armed = false;
                var boom = new InvalidOperationException("s10.8-02");
                var r = new Reactor(s).Add(() =>
                {
                    if (armed)
                        throw boom;
                });
                s.Pump();
                armed = true;
                var ex = Record.Exception(() => r.Execute());
                Assert.Null(ex);
                Assert.Same(boom, Assert.Single(log.Snapshot()));

                // nested: the exception does not reach the paused reaction that started it
                log.Clear();
                var reactor = new Reactor(s);
                bool armed2 = false;
                var boom2 = new InvalidOperationException("s10.8-02 nested");
                var inner = reactor.Add(() =>
                {
                    if (armed2)
                        throw boom2;
                });
                Exception nestedEx = new InvalidOperationException("not called");
                bool done = false;
                reactor.Add(() =>
                {
                    if (done)
                        return;
                    done = true;
                    armed2 = true;
                    Reaction.Pause(() => nestedEx = Record.Exception(() => inner.Execute()));
                });
                s.Pump();
                Assert.Null(nestedEx);
                Assert.Same(boom2, Assert.Single(log.Snapshot()));
            }
            finally
            {
                ShutdownManual(s);
            }
        }

        // ---- s10.10: a reaction that re-enters itself ----

        [Fact(DisplayName = "s10.10-01 Self re-entry merges reads into outer")]
        public void Rule_10_10_01_SelfReentryMergesNestedReadsIntoOutermostRun()
        {
            var s = new ManualScheduler();
            try
            {
                var a = new Register<int>(0);
                var b = new Register<int>(0);
                var c = new Register<int>(0);
                int runs = 0;
                int stage = 0; // 0: first run reads c; 1: outer reads a; 2: nested self reads b; 3: later runs read nothing
                Reaction r = null;
                r = new Reactor(s).Add(() =>
                {
                    runs++;
                    if (stage == 0)
                    {
                        var unused = c.Value;
                    }
                    else if (stage == 1)
                    {
                        var unused = a.Value;
                        Reaction.Pause(() =>
                        {
                            stage = 2;
                            r.Execute();
                            stage = 1;
                        });
                    }
                    else if (stage == 2)
                    {
                        var unused = b.Value;
                    }
                    else if (stage == 3)
                    {
                        // later runs keep reading what the outer run and the nested run read
                        var unusedA = a.Value;
                        var unusedB = b.Value;
                    }
                });
                s.Pump();
                Assert.Equal(1, runs);

                stage = 1;
                r.Execute();
                Assert.Equal(3, runs);
                stage = 3;

                c.Value = 1; // read only in the earlier run: unsubscribed
                s.Pump();
                Assert.Equal(3, runs);

                b.Value = 1; // read only in the nested run: kept
                s.Pump();
                Assert.Equal(4, runs);

                a.Value = 1; // read in the outer run
                s.Pump();
                Assert.Equal(5, runs);
            }
            finally
            {
                ShutdownManual(s);
            }
        }

        [Fact(DisplayName = "s10.10-02 Other inline reaction keeps own reads")]
        public void Rule_10_10_02_DifferentInlineReactionKeepsItsOwnReads()
        {
            var s = new ManualScheduler();
            try
            {
                var x = new Register<int>(0);
                var y = new Register<int>(0);
                var reactor = new Reactor(s);
                int innerRuns = 0;
                bool innerReadsY = false;
                var inner = reactor.Add(() =>
                {
                    innerRuns++;
                    if (innerReadsY)
                    {
                        var unused = y.Value;
                    }
                });
                int outerRuns = 0;
                bool nest = false;
                var outer = reactor.Add(() =>
                {
                    outerRuns++;
                    var unused = x.Value;
                    if (nest)
                    {
                        nest = false;
                        Reaction.Pause(() =>
                        {
                            innerReadsY = true;
                            inner.Execute();
                        });
                    }
                });
                s.Pump();
                Assert.Equal(1, outerRuns);
                Assert.Equal(1, innerRuns);

                nest = true;
                outer.Trigger();
                s.Pump();
                Assert.Equal(2, outerRuns);
                Assert.Equal(2, innerRuns);

                y.Value = 1;
                s.Pump();
                Assert.Equal(3, innerRuns);
                Assert.Equal(2, outerRuns);

                x.Value = 1;
                s.Pump();
                Assert.Equal(3, outerRuns);
                Assert.Equal(3, innerRuns);
            }
            finally
            {
                ShutdownManual(s);
            }
        }

        [Fact(DisplayName = "s10.10-03 Nested self lambda runs per nested call")]
        public void Rule_10_10_03_NestedSelfLambdaRunsOncePerNestedCall()
        {
            var s = new ManualScheduler();
            try
            {
                int runs = 0;
                int depthWanted = 0;
                Reaction r = null;
                r = new Reactor(s).Add(() =>
                {
                    runs++;
                    if (depthWanted > 0)
                    {
                        depthWanted--;
                        Reaction.Pause(() => r.Execute());
                        depthWanted++;
                    }
                });
                s.Pump();
                Assert.Equal(1, runs);
                depthWanted = 2;
                r.Execute();
                Assert.Equal(4, runs);
            }
            finally
            {
                ShutdownManual(s);
            }
        }

        // ---- s10.11: ordering ----

        [Fact(DisplayName = "s10.11-01 Inline run replaces a waiting run")]
        public void Rule_10_11_01_InlineRunTakesThePlaceOfAWaitingRun()
        {
            var s = new ManualScheduler();
            try
            {
                int runs = 0;
                var r = new Reactor(s).Add(() => runs++);
                s.Pump();
                Assert.Equal(1, runs);
                r.Trigger();
                r.Execute();
                Assert.Equal(2, runs);
                s.Pump();
                Assert.Equal(2, runs);
            }
            finally
            {
                ShutdownManual(s);
            }
        }

        [Fact(DisplayName = "s10.11-02 Trigger after inline run queues one run")]
        public void Rule_10_11_02_TriggerAfterInlineRunQueuesOneRun()
        {
            var s = new ManualScheduler();
            try
            {
                int runs = 0;
                var r = new Reactor(s).Add(() => runs++);
                s.Pump();
                r.Execute();
                Assert.Equal(2, runs);
                r.Trigger();
                r.Trigger();
                Assert.Equal(2, runs);
                s.Pump();
                Assert.Equal(3, runs);
            }
            finally
            {
                ShutdownManual(s);
            }
        }

        [Fact(DisplayName = "s10.11-03 Inline runs before waiting reactions")]
        public void Rule_10_11_03_InlineRunDoesNotWaitForTheQueue()
        {
            var s = new ManualScheduler();
            try
            {
                var order = new Order();
                var reactor = new Reactor(s);
                bool record = false;
                var other = reactor.Add(() => { if (record) order.Add("other"); });
                var r = reactor.Add(() => { if (record) order.Add("inline"); });
                s.Pump();
                record = true;
                other.Trigger();
                r.Execute();
                Assert.Equal(["inline"], order.Snapshot());
                s.Pump();
                Assert.Equal(["inline", "other"], order.Snapshot());
            }
            finally
            {
                ShutdownManual(s);
            }
        }

        [Fact(DisplayName = "s10.11-04 Trigger in nested self: run after outer")]
        public void Rule_10_11_04_TriggerDuringNestedSelfRunQueuesRunAfterOutermost()
        {
            var s = new ManualScheduler();
            try
            {
                int runs = 0;
                int stage = 0; // 1: outer, nests itself once; 2: nested, triggers itself
                bool nestedOnce = false;
                Reaction r = null;
                r = new Reactor(s).Add(() =>
                {
                    runs++;
                    if (stage == 1 && !nestedOnce)
                    {
                        nestedOnce = true;
                        Reaction.Pause(() =>
                        {
                            stage = 2;
                            r.Execute();
                            stage = 1;
                        });
                        stage = 0;
                    }
                    else if (stage == 2)
                    {
                        r.Trigger();
                    }
                });
                s.Pump();
                Assert.Equal(1, runs);

                stage = 1;
                r.Execute();
                Assert.Equal(3, runs); // outer and nested; the triggered run waits for the outermost run
                s.Pump();
                Assert.Equal(4, runs); // one run after the outermost run
                s.Pump();
                Assert.Equal(4, runs);
            }
            finally
            {
                ShutdownManual(s);
            }
        }

        // ---- s10.12: disposal ----

        [Fact(DisplayName = "s10.12-01 Disposed reaction: Execute runs nothing")]
        public void Rule_10_12_01_ExecuteOfDisposedReactionRunsNothing()
        {
            var s = new ManualScheduler();
            try
            {
                using var log = new Log();
                int runs = 0;
                var r = new Reactor(s).Add(() => runs++);
                s.Pump();
                Assert.Equal(1, runs);
                r.Dispose();
                s.Pump();
                var ex = Record.Exception(() => r.Execute());
                Assert.Null(ex);
                Assert.Equal(1, runs);
                Assert.Equal(0, log.Count);
            }
            finally
            {
                ShutdownManual(s);
            }
        }
    }
}
