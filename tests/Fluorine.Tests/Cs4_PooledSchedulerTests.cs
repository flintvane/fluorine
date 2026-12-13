using System;
using System.Collections.Generic;
using System.Threading;
using Xunit;

namespace Fluorine
{
    /// <summary>Helpers for the PooledScheduler tests. The test thread has no scheduler of its own.</summary>
    static class PooledSupport
    {
        /// <summary>Everything queued before the barrier has run once this returns (one FIFO, cs3.3).</summary>
        public static void Barrier(Scheduler s)
        {
            using var done = new ManualResetEventSlim(false);
            s.Queue(() => done.Set());
            done.Wait();
        }

        /// <summary>Scheduler.Current as seen by plain pool work items; the pooled scheduler is current only while one of its own items runs (cs4.4).</summary>
        public static Scheduler[] CurrentOnPool(int probes)
        {
            var seen = new Scheduler[probes];
            using var all = new CountdownEvent(probes);
            for (var i = 0; i < probes; i++)
            {
                var index = i;
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    seen[index] = Scheduler.Current;
                    all.Signal();
                });
            }

            all.Wait();
            return seen;
        }

        /// <summary>Spins, without a timeout, until the thread waits. A caller of Reactive.Shutdown waits only after it has requested every shutdown (cs3.11).</summary>
        public static void WaitUntilBlocked(Thread thread)
        {
            while ((thread.ThreadState & System.Threading.ThreadState.WaitSleepJoin) == 0)
                Thread.Yield();
        }

        public static void AssertNoCurrentOnPool()
        {
            foreach (var s in CurrentOnPool(64))
                Assert.Null(s);
        }
    }

    /// <summary>PooledScheduler (semantics-cs.md 4.4) and the Shutdown paths of section 3 on it.</summary>
    public class Cs4_PooledSchedulerTests : AcceptanceTest
    {
        // ---- Running items (cs4.4)

        [Fact(DisplayName = "cs4.4-01 Item runs on a pool thread, Current = S")]
        public void Rule_4_4_01_ItemRunsOnPoolThreadAsCurrent()
        {
            var s = PooledScheduler.CreateNew("pooled-current");
            Scheduler seen = null;
            var onPool = false;
            using var done = new ManualResetEventSlim(false);
            s.Queue(() =>
            {
                seen = Scheduler.Current;
                onPool = Thread.CurrentThread.IsThreadPoolThread;
                done.Set();
            });
            done.Wait();

            Assert.Same(s, seen);
            Assert.True(onPool);
            Assert.Null(Scheduler.Current);
        }

        [Fact(DisplayName = "cs4.4-02 Current is S in every item, else null")]
        public void Rule_4_4_02_CurrentOnlyWhileItemRuns()
        {
            var s = PooledScheduler.CreateNew("pooled-only-while");
            const int n = 200;
            var seen = new Scheduler[n];
            using var all = new CountdownEvent(n);
            for (var i = 0; i < n; i++)
            {
                var index = i;
                s.Queue(() =>
                {
                    seen[index] = Scheduler.Current;
                    Thread.Yield();
                    all.Signal();
                });
            }

            all.Wait();
            PooledSupport.Barrier(s);

            foreach (var item in seen)
                Assert.Same(s, item);
            PooledSupport.AssertNoCurrentOnPool();
            Assert.Null(Scheduler.Current);
        }

        [Fact(DisplayName = "cs4.4-03 Items run in order, one at a time")]
        public void Rule_4_4_03_InOrderOneAtATime()
        {
            var s = PooledScheduler.CreateNew("pooled-order");
            const int n = 2000;
            var order = new List<int>();
            var active = 0;
            var overlap = false;
            using var done = new ManualResetEventSlim(false);
            for (var i = 0; i < n; i++)
            {
                var index = i;
                s.Queue(() =>
                {
                    if (Interlocked.Increment(ref active) > 1)
                        overlap = true;
                    order.Add(index);
                    Thread.Yield();
                    Interlocked.Decrement(ref active);
                    if (index == n - 1)
                        done.Set();
                });
            }

            done.Wait();

            Assert.False(overlap);
            Assert.Equal(n, order.Count);
            for (var i = 0; i < n; i++)
                Assert.Equal(i, order[i]);
        }

        [Fact(DisplayName = "cs4.4-04 Many producers: one at a time, in order")]
        public void Rule_4_4_04_ManyProducers()
        {
            var s = PooledScheduler.CreateNew("pooled-producers");
            const int producers = 8;
            const int each = 2000;
            var last = new int[producers];
            for (var p = 0; p < producers; p++)
                last[p] = -1;
            var active = 0;
            var overlap = false;
            var orderBroken = false;
            using var all = new CountdownEvent(producers * each);
            using var start = new ManualResetEventSlim(false);
            var threads = new Thread[producers];
            for (var p = 0; p < producers; p++)
            {
                var producer = p;
                threads[p] = new Thread(() =>
                {
                    start.Wait();
                    for (var i = 0; i < each; i++)
                    {
                        var index = i;
                        s.Queue(() =>
                        {
                            if (Interlocked.Increment(ref active) > 1)
                                overlap = true;
                            if (last[producer] != index - 1)
                                orderBroken = true;
                            last[producer] = index;
                            Interlocked.Decrement(ref active);
                            all.Signal();
                        });
                    }
                }) { IsBackground = true };
                threads[p].Start();
            }

            start.Set();
            foreach (var t in threads)
                t.Join();
            all.Wait();

            Assert.False(overlap);
            Assert.False(orderBroken);
            for (var p = 0; p < producers; p++)
                Assert.Equal(each - 1, last[p]);
        }

        [Fact(DisplayName = "cs4.4-05 Reactions run on S and rerun on a write")]
        public void Rule_4_4_05_ReactionsRunOnPooled()
        {
            using var log = new Log();
            var s = PooledScheduler.CreateNew("pooled-reaction");
            var reg = new Register<int>(0);
            var seenScheduler = new List<Scheduler>();
            var seenValue = new List<int>();
            var seenRecording = new List<bool>();
            var seenReaction = new List<bool>();
            using var ran = new SemaphoreSlim(0);
            new Reactor(s).Add(() =>
            {
                seenValue.Add(reg.Value);
                seenScheduler.Add(Scheduler.Current);
                seenRecording.Add(Reaction.IsRecording);
                seenReaction.Add(Reaction.Current != null);
                ran.Release();
            });
            ran.Wait();
            reg.Value = 1;
            ran.Wait();

            Assert.Equal(new[] { 0, 1 }, seenValue);
            Assert.All(seenScheduler, x => Assert.Same(s, x));
            Assert.All(seenRecording, Assert.True);
            Assert.All(seenReaction, Assert.True);
            Assert.Equal(0, log.Count);
        }

        [Fact(DisplayName = "cs4.4-06 Reactor() inside an item belongs to S")]
        public void Rule_4_4_06_DefaultReactorInsideItem()
        {
            using var log = new Log();
            var s = PooledScheduler.CreateNew("pooled-default-reactor");
            Scheduler seen = null;
            Exception error = null;
            using var ran = new ManualResetEventSlim(false);
            s.Queue(() =>
            {
                try
                {
                    new Reactor().Add(() =>
                    {
                        seen = Scheduler.Current;
                        ran.Set();
                    });
                }
                catch (Exception ex)
                {
                    error = ex;
                    ran.Set();
                }
            });
            ran.Wait();

            Assert.Null(error);
            Assert.Same(s, seen);
            Assert.Equal(0, log.Count);
        }

        [Fact(DisplayName = "cs4.4-07 Pause ends with its reaction")]
        public void Rule_4_4_07_PauseEndsWithReaction()
        {
            using var log = new Log();
            var s = PooledScheduler.CreateNew("pooled-pause");
            using var first = new ManualResetEventSlim(false);
            using var second = new ManualResetEventSlim(false);
            using var third = new ManualResetEventSlim(false);
            var secondRecording = false;
            var secondInReaction = false;
            var actionInReaction = true;
            var actionRecording = true;
            new Reactor(s).Add(() =>
            {
                Reaction.PauseRecording();
                first.Set();
            });
            first.Wait();
            new Reactor(s).Add(() =>
            {
                secondRecording = Reaction.IsRecording;
                secondInReaction = Reaction.Current != null;
                second.Set();
            });
            second.Wait();
            s.Queue(() =>
            {
                actionInReaction = Reaction.Current != null;
                actionRecording = Reaction.IsRecording;
                third.Set();
            });
            third.Wait();

            Assert.True(secondRecording);
            Assert.True(secondInReaction);
            Assert.False(actionInReaction);
            Assert.False(actionRecording);
            Assert.Equal(0, log.Count);
        }

        [Fact(DisplayName = "cs4.4-08 Run on S, result back")]
        public void Rule_4_4_08_RunFromOutside()
        {
            using var log = new Log();
            var s = PooledScheduler.CreateNew("pooled-run");
            var viaAction = false;
            Scheduler seen = null;
            s.Run(() =>
            {
                seen = Scheduler.Current;
                viaAction = Thread.CurrentThread.IsThreadPoolThread;
            });
            var result = s.Run(() => Scheduler.Current);
            var failure = new InvalidOperationException("from the action");
            var thrown = Assert.Throws<InvalidOperationException>(() => s.Run((Action)(() => throw failure)));
            var thrownFunc = Assert.Throws<InvalidOperationException>(() => s.Run<int>(() => throw failure));

            Assert.Same(s, seen);
            Assert.True(viaAction);
            Assert.Same(s, result);
            Assert.Same(failure, thrown);
            Assert.Same(failure, thrownFunc);
            Assert.Equal(0, log.Count);
        }

        [Fact(DisplayName = "cs4.4-09 Run inside an item runs inline")]
        public void Rule_4_4_09_RunInsideItemIsInline()
        {
            using var log = new Log();
            var s = PooledScheduler.CreateNew("pooled-run-inline");
            int outer = 0, inner = 0, innerFunc = 0, value = 0;
            using var done = new ManualResetEventSlim(false);
            s.Queue(() =>
            {
                outer = Thread.CurrentThread.ManagedThreadId;
                s.Run(() => inner = Thread.CurrentThread.ManagedThreadId);
                value = s.Run(() =>
                {
                    innerFunc = Thread.CurrentThread.ManagedThreadId;
                    return 42;
                });
                done.Set();
            });
            done.Wait();

            Assert.NotEqual(0, outer);
            Assert.Equal(outer, inner);
            Assert.Equal(outer, innerFunc);
            Assert.Equal(42, value);
            Assert.Equal(0, log.Count);
        }

        [Fact(DisplayName = "cs4.4-10 Throwing action is logged, S goes on")]
        public void Rule_4_4_10_ThrowingActionIsLogged()
        {
            using var log = new Log();
            var s = PooledScheduler.CreateNew("pooled-throws");
            var failure = new InvalidOperationException("action failed");
            var after = 0;
            using var done = new ManualResetEventSlim(false);
            s.Queue(() => throw failure);
            s.Queue(() =>
            {
                after++;
                done.Set();
            });
            done.Wait();

            Assert.Equal(1, after);
            var logged = log.Snapshot();
            Assert.Single(logged);
            Assert.Same(failure, logged[0]);
        }

        // ---- Only one at a time (cs4.4)

        [Fact(DisplayName = "cs4.4-11 Second CreateNew throws, first works")]
        public void Rule_4_4_11_SecondCreateNewThrows()
        {
            using var log = new Log();
            var s = PooledScheduler.CreateNew("pooled-first");
            Assert.Throws<ReactiveException>(() => PooledScheduler.CreateNew("pooled-second"));

            Assert.Same(s, s.Run(() => Scheduler.Current));
            Assert.Equal(0, log.Count);
        }

        [Fact(DisplayName = "cs4.4-12 New one possible after first finished")]
        public void Rule_4_4_12_NewOneAfterFirstFinished()
        {
            using var log = new Log();
            var first = PooledScheduler.CreateNew("pooled-gen1");
            first.Shutdown();
            Reactive.Shutdown();

            var second = PooledScheduler.CreateNew("pooled-gen2");
            var ran = 0;
            using var reacted = new ManualResetEventSlim(false);
            new Reactor(second).Add(() =>
            {
                ran++;
                reacted.Set();
            });
            reacted.Wait();

            Assert.Same(second, second.Run(() => Scheduler.Current));
            Assert.Equal(1, ran);
            Assert.Equal(0, log.Count);
        }

        [Fact(DisplayName = "cs4.4-13 CreateNew throws until shutdown finished")]
        public void Rule_4_4_13_CreateNewWhileFinishing()
        {
            using var log = new Log();
            var first = PooledScheduler.CreateNew("pooled-finishing");
            using var entered = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            PooledScheduler second = null;
            try
            {
                first.Queue(() =>
                {
                    entered.Set();
                    release.Wait();
                });
                entered.Wait();
                first.Shutdown();

                Assert.Throws<ReactiveException>(() => PooledScheduler.CreateNew("pooled-too-early"));
            }
            finally
            {
                release.Set();
            }

            Reactive.Shutdown();
            second = PooledScheduler.CreateNew("pooled-after-finish");

            Assert.Same(second, second.Run(() => Scheduler.Current));
            Assert.Equal(0, log.Count);
        }

        [Fact(DisplayName = "cs4.4-14 CreateNew(null or empty) throws")]
        public void Rule_4_4_14_CreateNewBadName()
        {
            using var log = new Log();
            Assert.Throws<ArgumentException>(() => PooledScheduler.CreateNew(null));
            Assert.Throws<ArgumentException>(() => PooledScheduler.CreateNew(""));

            // no scheduler was created by the failed calls, so this one is the first and works
            var s = PooledScheduler.CreateNew("pooled-named");
            Assert.Same(s, s.Run(() => Scheduler.Current));
            Assert.Equal(0, log.Count);
        }

        // ---- Shutdown paths (cs3.8, cs3.11, cs3.17), as ShutdownPathTests runs them on the other schedulers

        [Fact(DisplayName = "cs4.4-15 Idle Shutdown from another thread")]
        public void Rule_4_4_15_IdleShutdown()
        {
            using var log = new Log();
            var s = PooledScheduler.CreateNew("pooled-idle");
            var reg = new Register<int>(0);
            var c = new RunCounter();
            using var first = new ManualResetEventSlim(false);
            var reactor = new Reactor(s);
            reactor.Add(() =>
            {
                var unused = reg.Value;
                c.Hit();
                first.Set();
            });
            first.Wait();

            s.Shutdown();
            Reactive.Shutdown();

            Assert.Null(reactor.Add(c.Hit));
            reg.Value = 1;
            Assert.Equal(1, c.N);
            PooledSupport.AssertNoCurrentOnPool();
            Assert.Equal(0, log.Count);
        }

        [Fact(DisplayName = "cs4.4-16 Shutdown while an item runs")]
        public void Rule_4_4_16_ShutdownWhileItemRuns()
        {
            using var log = new Log();
            var s = PooledScheduler.CreateNew("pooled-running");
            var reg = new Register<int>(0);
            var c = new RunCounter();
            using var first = new ManualResetEventSlim(false);
            new Reactor(s).Add(() =>
            {
                var unused = reg.Value;
                c.Hit();
                first.Set();
            });
            first.Wait();

            using var entered = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            Scheduler seen = null;
            var itemFinished = false;
            var queuedRan = false;
            try
            {
                s.Queue(() =>
                {
                    entered.Set();
                    release.Wait();
                    seen = Scheduler.Current;
                    itemFinished = true;
                });
                entered.Wait();
                s.Queue(() => queuedRan = true);
                reg.Value = 1;

                s.Shutdown(); // a request: returns while the item still runs
            }
            finally
            {
                release.Set();
            }

            Reactive.Shutdown();

            Assert.True(itemFinished);
            Assert.Same(s, seen);
            Assert.False(queuedRan);
            Assert.Equal(1, c.N);
            PooledSupport.AssertNoCurrentOnPool();
            Assert.Equal(0, log.Count);
        }

        [Fact(DisplayName = "cs4.4-17 Shutdown from its own reaction")]
        public void Rule_4_4_17_ShutdownFromOwnReaction()
        {
            using var log = new Log();
            var s = PooledScheduler.CreateNew("pooled-own-reaction");
            using var done = new ManualResetEventSlim(false);
            Exception error = null;
            Scheduler currentAfter = null;
            bool rest = false, queuedBefore = false, queuedAfter = false;
            var reactor = new Reactor(s);
            reactor.Add(() =>
            {
                s.Queue(() => queuedBefore = true);
                try
                {
                    s.Shutdown();
                }
                catch (Exception ex)
                {
                    error = ex;
                }

                s.Queue(() => queuedAfter = true);
                currentAfter = Scheduler.Current;
                rest = true;
                done.Set();
            });
            done.Wait();
            Reactive.Shutdown();

            Assert.Null(error);
            Assert.True(rest);
            // The shutdown finishes only when the running reaction returns, so S is still installed inside it (cs3.6, s11.16).
            Assert.Same(s, currentAfter);
            Assert.False(queuedBefore);
            Assert.False(queuedAfter);
            Assert.Null(reactor.Add(() => { }));
            PooledSupport.AssertNoCurrentOnPool();
            Assert.Equal(0, log.Count);
        }

        [Fact(DisplayName = "cs4.4-18 Shutdown from another scheduler")]
        public void Rule_4_4_18_ShutdownFromOtherScheduler()
        {
            using var log = new Log();
            var s = PooledScheduler.CreateNew("pooled-target");
            var other = ThreadScheduler.CreateNew("pooled-other");
            using var entered = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            using var requested = new ManualResetEventSlim(false);
            var itemFinished = false;
            var queuedRan = false;
            try
            {
                s.Queue(() =>
                {
                    entered.Set();
                    release.Wait();
                    itemFinished = true;
                });
                entered.Wait();
                s.Queue(() => queuedRan = true);
                new Reactor(other).Add(() =>
                {
                    s.Shutdown();
                    requested.Set();
                });
                requested.Wait(); // Shutdown returned although the item of S is still held
            }
            finally
            {
                release.Set();
            }

            Reactive.Shutdown();

            Assert.True(itemFinished);
            Assert.False(queuedRan);
            Assert.Equal(0, log.Count);
        }

        [Fact(DisplayName = "cs4.4-19 After finish all work is refused")]
        public void Rule_4_4_19_AfterFinished()
        {
            using var log = new Log();
            var s = PooledScheduler.CreateNew("pooled-after");
            s.Shutdown();
            s.Shutdown();
            Reactive.Shutdown();

            s.Shutdown();
            bool queued = false, ran = false;
            s.Queue(() => queued = true);
            var c = new RunCounter();
            Assert.Null(new Reactor(s).Add(c.Hit));
            Assert.Throws<ReactiveException>(() => s.Run(() => ran = true));
            Assert.Throws<ReactiveException>(() => s.Run(() => 1));

            Assert.False(queued);
            Assert.False(ran);
            Assert.Equal(0, c.N);
            PooledSupport.AssertNoCurrentOnPool();
            Assert.Equal(0, log.Count);
        }

        [Fact(DisplayName = "cs4.4-20 Run during shutdown throws")]
        public void Rule_4_4_20_RunDuringShutdown()
        {
            using var log = new Log();
            var s = PooledScheduler.CreateNew("pooled-run-shutdown");
            using var entered = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            var ran = false;
            Exception thrown = null;
            try
            {
                s.Queue(() =>
                {
                    entered.Set();
                    release.Wait();
                });
                entered.Wait();
                s.Shutdown();

                var caller = new Thread(() =>
                {
                    try
                    {
                        s.Run(() => ran = true);
                    }
                    catch (Exception ex)
                    {
                        thrown = ex;
                    }
                }) { IsBackground = true };
                caller.Start();
                release.Set();
                caller.Join();
            }
            finally
            {
                release.Set();
            }

            Reactive.Shutdown();

            Assert.IsType<ReactiveException>(thrown);
            Assert.False(ran);
            Assert.Equal(0, log.Count);
        }

        [Fact(DisplayName = "cs4.4-21 Second Shutdown starts nothing new")]
        public void Rule_4_4_21_SecondShutdown()
        {
            using var log = new Log();
            var s = PooledScheduler.CreateNew("pooled-twice");
            using var entered = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            Exception error = null;
            var itemFinished = false;
            try
            {
                s.Queue(() =>
                {
                    entered.Set();
                    release.Wait();
                    itemFinished = true;
                });
                entered.Wait();
                s.Shutdown();
                s.Shutdown();
                var other = new Thread(() =>
                {
                    try
                    {
                        s.Shutdown();
                    }
                    catch (Exception ex)
                    {
                        error = ex;
                    }
                }) { IsBackground = true };
                other.Start();
                other.Join();
            }
            finally
            {
                release.Set();
            }

            Reactive.Shutdown();
            s.Shutdown();

            Assert.Null(error);
            Assert.True(itemFinished);
            PooledSupport.AssertNoCurrentOnPool();
            Assert.Equal(0, log.Count);
        }

        [Fact(DisplayName = "cs4.4-22 Reactive.Shutdown waits for the item")]
        public void Rule_4_4_22_ReactiveShutdownWaits()
        {
            using var log = new Log();
            var s = PooledScheduler.CreateNew("pooled-reactive-shutdown");
            using var entered = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            var itemFinished = false;
            var queuedRan = false;
            Thread caller = null;
            try
            {
                s.Queue(() =>
                {
                    entered.Set();
                    release.Wait();
                    itemFinished = true;
                });
                entered.Wait();
                s.Queue(() => queuedRan = true);

                caller = new Thread(Reactive.Shutdown) { IsBackground = true };
                caller.Start();
                PooledSupport.WaitUntilBlocked(caller); // the shutdown is requested, the item of S still runs
            }
            finally
            {
                release.Set();
            }

            caller.Join();

            Assert.True(itemFinished);
            Assert.False(queuedRan);
            PooledSupport.AssertNoCurrentOnPool();
            Assert.Equal(0, log.Count);
        }

        [Fact(DisplayName = "cs4.4-23 Reactive.Shutdown inside an item")]
        public void Rule_4_4_23_ReactiveShutdownInsideItem()
        {
            using var log = new Log();
            var s = PooledScheduler.CreateNew("pooled-inside");
            using var returned = new ManualResetEventSlim(false);
            Exception error = null;
            s.Queue(() =>
            {
                try
                {
                    Reactive.Shutdown(); // does not wait for the scheduler of its own thread
                }
                catch (Exception ex)
                {
                    error = ex;
                }

                returned.Set();
            });
            returned.Wait();
            Reactive.Shutdown();

            Assert.Null(error);
            PooledSupport.AssertNoCurrentOnPool();
            Assert.Equal(0, log.Count);
        }
    }
}
