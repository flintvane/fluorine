using System;
using System.Threading;
using Xunit;

namespace Fluorine
{
    /// <summary>Shutdown rules on a ThreadScheduler, rewritten for the shutdown-as-a-request semantics (easier-scheduler).</summary>
    public class ShutdownRuleTests : AcceptanceTest
    {
        static (ManualResetEventSlim entered, ManualResetEventSlim release) Gate(Scheduler s, Action afterRelease = null)
        {
            var entered = new ManualResetEventSlim(false);
            var release = new ManualResetEventSlim(false);
            s.Queue(() =>
            {
                entered.Set();
                release.Wait();
                afterRelease?.Invoke();
            });
            entered.Wait();
            return (entered, release);
        }

        static void ShutdownAndJoin(ThreadScheduler s, Thread t)
        {
            s.Shutdown();
            t.Join();
        }

        [Fact(DisplayName = "cs2.4-02 Reactor made during shutdown: disposed")]
        public void Rule_2_4_02_ReactorDuringShutdownActsDisposed()
        {
            var s = Harness.Create();
            var t = s.Run(() => Thread.CurrentThread);
            Reaction created = null;
            bool madeIt = false;
            int runs = 0;
            var (_, release) = Gate(s, () =>
            {
                created = new Reactor(s).Add(() => runs++);
                madeIt = true;
            });
            s.Shutdown();
            release.Set();
            t.Join();
            Assert.True(madeIt);
            Assert.Null(created);
            Assert.Equal(0, runs);
        }

        [Fact(DisplayName = "cs9.2-01 Dispose during shutdown: never reruns")]
        public void Rule_9_2_01_ShutdownDetachesWithoutQueuedRun()
        {
            using var log = new Log();
            var s = Harness.Create();
            var t = s.Run(() => Thread.CurrentThread);
            var reg = new Register<int>(0);
            var c = new RunCounter();
            var reactor = new Reactor(s);
            var first = new ManualResetEventSlim(false);
            reactor.Add(() =>
            {
                var unused = reg.Value;
                c.Hit();
                first.Set();
            });
            first.Wait();
            Exception error = null;
            var (_, release) = Gate(s, () =>
            {
                try
                {
                    reactor.Dispose();
                }
                catch (Exception ex)
                {
                    error = ex;
                }
            });
            s.Shutdown();
            release.Set();
            t.Join();
            Assert.Null(error);
            reg.Value = 1;
            var s2 = Harness.Create();
            s2.Run(() => reg.Value = 2);
            Assert.Equal(1, c.N);
            Assert.Equal(0, log.Count);
        }

        [Fact(DisplayName = "s11.15-01 After shutdown no reaction runs again")]
        public void Rule_11_15_QueuedWorkStopsAndReactorsDisposed()
        {
            var s = Harness.Create();
            var t = s.Run(() => Thread.CurrentThread);
            var reg = new Register<int>(0);
            var c = new RunCounter();
            var first = new ManualResetEventSlim(false);
            var reactor = new Reactor(s);
            reactor.Add(() =>
            {
                var unused = reg.Value;
                c.Hit();
                first.Set();
            });
            first.Wait();
            var (_, release) = Gate(s);
            bool action = false;
            s.Queue(() => action = true);
            reg.Value = 1;
            s.Shutdown();
            release.Set();
            t.Join();
            reg.Value = 2;
            Assert.False(action);
            Assert.Equal(1, c.N);
            Assert.Null(reactor.Add(c.Hit));
        }

        [Fact(DisplayName = "cs3.6-01 cs3.6-02 Scheduler.Current is S on its own thread")]
        public void Rule_3_6_CurrentIsThreadStaticAndClearedAfterShutdown()
        {
            var s = Harness.Create();
            var (seen, owner) = s.Run(() => (Scheduler.Current, Thread.CurrentThread));
            Assert.Same(s, seen);
            Assert.Same(s, Scheduler.ForThread(owner));
            Assert.Null(Scheduler.Current);
            ShutdownAndJoin(s, owner);
            Assert.Null(Scheduler.ForThread(owner));
        }

        [Fact(DisplayName = "cs3.3-08 Action queued after shutdown never runs")]
        public void Rule_3_3_08_ActionQueuedAfterShutdownBeganIgnored()
        {
            using var log = new Log();
            var s = Harness.Create();
            var t = s.Run(() => Thread.CurrentThread);
            var done = new ManualResetEventSlim(false);
            int a2 = 0;
            s.Queue(() =>
            {
                s.Shutdown();
                s.Queue(() => a2++);
                done.Set();
            });
            done.Wait();
            t.Join();
            Assert.Equal(0, a2);
            Assert.Equal(0, log.Count);
        }

        [Fact(DisplayName = "cs3.3-12 Queued action does not run after request")]
        public void Rule_3_3_12_QueuedActionDoesNotRun()
        {
            using var log = new Log();
            var s = Harness.Create();
            var t = s.Run(() => Thread.CurrentThread);
            var (_, release) = Gate(s);
            int n = 0;
            s.Queue(() => n++);
            s.Queue(() => n++);
            s.Shutdown();
            release.Set();
            t.Join();
            Assert.Equal(0, n);
            Assert.Equal(0, log.Count);
        }

        [Fact(DisplayName = "cs3.8-03 Queued runs do not run after request")]
        public void Rule_3_8_03_QueuedRunsDoNotRun()
        {
            var s = Harness.Create();
            var t = s.Run(() => Thread.CurrentThread);
            var reactor = new Reactor(s);
            var reactions = new Reaction[3];
            var c = new RunCounter();
            for (int i = 0; i < reactions.Length; i++)
                reactions[i] = reactor.Add(c.Hit);
            s.Run(() => { });
            Assert.Equal(3, c.N);
            var (_, release) = Gate(s);
            foreach (var r in reactions)
                r.Trigger();
            s.Shutdown();
            release.Set();
            t.Join();
            Assert.Equal(3, c.N);
        }

        [Fact(DisplayName = "cs3.8-05 Shutdown works from any thread")]
        public void Rule_3_8_05_ShutdownFromAnyThread()
        {
            var fromTest = Harness.Create();
            var thread = fromTest.Run(() => Thread.CurrentThread);
            ShutdownAndJoin(fromTest, thread);
            Assert.Null(Scheduler.ForThread(thread));

            var target = Harness.Create();
            var other = Harness.Create();
            var targetThread = target.Run(() => Thread.CurrentThread);
            other.Run(() => target.Shutdown());
            targetThread.Join();
            Assert.Null(Scheduler.ForThread(targetThread));
        }

        static void ShutdownInsideReaction(bool paused)
        {
            using var log = new Log();
            var s = Harness.Create();
            var t = s.Run(() => Thread.CurrentThread);
            Exception error = null;
            bool rest = false;
            var done = new ManualResetEventSlim(false);
            new Reactor(s).Add(() =>
            {
                try
                {
                    if (paused)
                        using (Reaction.Pause())
                            s.Shutdown();
                    else
                        s.Shutdown();
                }
                catch (Exception ex)
                {
                    error = ex;
                }

                rest = true;
                done.Set();
            });
            done.Wait();
            t.Join();
            Assert.Null(error);
            Assert.True(rest);
            Assert.Null(Scheduler.ForThread(t));
            Assert.Equal(0, log.Count);
        }

        [Fact(DisplayName = "cs3.8-06 Shutdown inside reaction is allowed")]
        public void Rule_3_8_06_ShutdownInsideReactionAllowed() => ShutdownInsideReaction(false);

        [Fact(DisplayName = "cs3.8-07 Shutdown in paused reaction allowed")]
        public void Rule_3_8_07_ShutdownInsidePausedReactionAllowed() => ShutdownInsideReaction(true);

        [Fact(DisplayName = "cs3.8-08 Shutdown of other sched in reaction")]
        public void Rule_3_8_08_ShutdownInsideReactionOfOtherScheduler()
        {
            using var log = new Log();
            var s1 = Harness.Create();
            var t1 = s1.Run(() => Thread.CurrentThread);
            var s2 = Harness.Create();
            Exception error = null;
            var done = new ManualResetEventSlim(false);
            new Reactor(s2).Add(() =>
            {
                try
                {
                    s1.Shutdown();
                }
                catch (Exception ex)
                {
                    error = ex;
                }

                done.Set();
            });
            done.Wait();
            t1.Join();
            Assert.Null(error);
            Assert.Null(Scheduler.ForThread(t1));
            Assert.Equal(5, s2.Run(() => 5));
            Assert.Equal(0, log.Count);
        }

        [Fact(DisplayName = "cs3.8-12 Reaction added during shutdown never runs")]
        public void Rule_3_8_12_FirstRunCreatedDuringShutdownRefused()
        {
            var s = Harness.Create();
            var t = s.Run(() => Thread.CurrentThread);
            var reactor = new Reactor(s);
            int runs = 0;
            bool added = false;
            var (_, release) = Gate(s, () =>
            {
                reactor.Add(() => runs++);
                added = true;
            });
            s.Shutdown();
            release.Set();
            t.Join();
            Assert.True(added);
            Assert.Equal(0, runs);
        }

        [Fact(DisplayName = "cs3.8-13 Shutdown drops a weak reactor's run")]
        public void Rule_3_8_13_ShutdownDropsQueuedRunOfWeakReactorAndDisposesIt()
        {
            var scheduler = new ManualScheduler();
            var reg = new Register<int>(0);
            var counter = new RunCounter();
            var reactor = new Reactor(scheduler, false);
            reactor.Add(() =>
            {
                var unused = reg.Value;
                counter.Hit();
            });
            Assert.Equal(0, counter.N);

            scheduler.Shutdown();
            scheduler.Pump();
            Assert.Equal(0, counter.N);
            Assert.Null(reactor.Add(counter.Hit));
            reg.Value = 1;
            scheduler.Pump();
            Assert.Equal(0, counter.N);
        }

        [Fact(DisplayName = "cs3.8-35 Second Shutdown starts nothing new")]
        public void Rule_3_8_35_SecondShutdownStartsNothingNew()
        {
            using var log = new Log();
            var s = Harness.Create();
            var t = s.Run(() => Thread.CurrentThread);
            var (_, release) = Gate(s);
            s.Shutdown();
            s.Shutdown();
            var other = new Thread(s.Shutdown) { IsBackground = true };
            other.Start();
            other.Join();
            release.Set();
            t.Join();
            s.Shutdown();
            Assert.Null(Scheduler.ForThread(t));
            Assert.Equal(0, log.Count);
        }

        [Fact(DisplayName = "cs3.11-01 Reactive.Shutdown ends all schedulers")]
        public void Rule_3_11_01_ReactiveShutdownShutsAll()
        {
            var schedulers = new[] { Harness.Create(), Harness.Create(), Harness.Create() };
            var threads = new Thread[schedulers.Length];
            var releases = new ManualResetEventSlim[schedulers.Length];
            var ran = new bool[schedulers.Length];
            for (int i = 0; i < schedulers.Length; i++)
            {
                threads[i] = schedulers[i].Run(() => Thread.CurrentThread);
                releases[i] = Gate(schedulers[i]).release;
                int index = i;
                schedulers[i].Queue(() => ran[index] = true);
            }

            var started = new ManualResetEvent(false);
            var caller = new Thread(() =>
            {
                started.Set();
                Reactive.Shutdown();
            }) { IsBackground = true };
            caller.Start();
            Harness.WaitUntilBlocked(caller, started);
            foreach (var r in releases)
                r.Set();
            caller.Join();
            for (int i = 0; i < schedulers.Length; i++)
            {
                Assert.False(ran[i], "queued work of scheduler " + i + " ran");
                Assert.Null(Scheduler.ForThread(threads[i]));
                threads[i].Join();
            }
        }

        [Fact(DisplayName = "cs3.11-02 Reactive.Shutdown informs all at once")]
        public void Rule_3_11_02_ReactiveShutdownInformsWithoutWaitingBetween()
        {
            var s1 = Harness.Create();
            var s2 = Harness.Create();
            var t2 = s2.Run(() => Thread.CurrentThread);
            var (_, g1) = Gate(s1);
            var (_, g2) = Gate(s2);
            var returned = new ManualResetEventSlim(false);
            var caller = new Thread(() =>
            {
                Reactive.Shutdown();
                returned.Set();
            }) { IsBackground = true };
            caller.Start();
            g2.Set();
            t2.Join(); // S2 finishes while S1 is still held
            Assert.False(g1.IsSet);
            Assert.False(returned.IsSet);
            g1.Set();
            caller.Join();
            Assert.True(returned.IsSet);
        }

        [Fact(DisplayName = "cs3.11-03 Reactive.Shutdown in reaction allowed")]
        public void Rule_3_11_03_ReactiveShutdownInsideReactionAllowed()
        {
            using var log = new Log();
            var other = Harness.Create();
            var otherThread = other.Run(() => Thread.CurrentThread);
            var s = Harness.Create();
            var t = s.Run(() => Thread.CurrentThread);
            Exception error = null;
            Scheduler otherAfter = other;
            var done = new ManualResetEventSlim(false);
            new Reactor(s).Add(() =>
            {
                try
                {
                    Reactive.Shutdown();
                }
                catch (Exception ex)
                {
                    error = ex;
                }

                otherAfter = Scheduler.ForThread(otherThread);
                done.Set();
            });
            done.Wait();
            t.Join();
            Assert.Null(error);
            Assert.Null(otherAfter);
            Assert.Null(Scheduler.ForThread(t));
            Assert.Equal(0, log.Count);
        }
    }
}
