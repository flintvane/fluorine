using System;
using System.Threading;
using Xunit;

namespace Fluorine
{
    /// <summary>A scheduler under test, with the thread it owns and, for an attached loop, a way to post a raw loop message.</summary>
    sealed class ShutdownSubject : IDisposable
    {
        public Scheduler S;
        public Thread T;
        public bool OwnsLoop;
        public Action<Action> PostToLoop;
        public IDisposable Owner;

        public static ShutdownSubject Thread_()
        {
            var s = ThreadScheduler.CreateNew("shutdown-thread");
            return new ShutdownSubject { S = s, T = s.Run(() => Thread.CurrentThread), OwnsLoop = true };
        }

        public static ShutdownSubject DispatcherNew()
        {
            var s = DispatcherScheduler.CreateNew("shutdown-dispatcher");
            return new ShutdownSubject { S = s, T = s.Run(() => Thread.CurrentThread), OwnsLoop = true };
        }

        public static ShutdownSubject DispatcherAttached()
        {
            var loop = DispatcherLoop.Start();
            return new ShutdownSubject
            {
                S = loop.Scheduler, T = loop.Thread, OwnsLoop = false, Owner = loop,
                PostToLoop = a => loop.Dispatcher.BeginInvoke(a)
            };
        }

        public static ShutdownSubject WinFormsNew()
        {
            var s = WinFormsScheduler.CreateNew("shutdown-winforms");
            return new ShutdownSubject { S = s, T = s.Run(() => Thread.CurrentThread), OwnsLoop = true };
        }

        public static ShutdownSubject WinFormsAttached()
        {
            var loop = WinFormsLoop.Start();
            return new ShutdownSubject
            {
                S = loop.Scheduler, T = loop.Thread, OwnsLoop = false, Owner = loop,
                PostToLoop = a => loop.Form.BeginInvoke(a)
            };
        }

        /// <summary>Waits, without a timeout, until the shutdown of S has finished: Reactive.Shutdown returns only when every
        /// scheduler has finished (cs3.11); the test thread has no scheduler of its own.</summary>
        public void WaitFinished() => Reactive.Shutdown();

        /// <summary>A created loop ends (cs3.7, cs4.3); an attached loop keeps running and still runs a raw loop message.</summary>
        public void AssertLoopAfterShutdown()
        {
            if (OwnsLoop)
            {
                T.Join();
                Assert.False(T.IsAlive);
                return;
            }

            var ran = new ManualResetEventSlim(false);
            PostToLoop(() => ran.Set());
            ran.Wait();
            Assert.True(T.IsAlive);
        }

        /// <summary>Raw loop message that runs after everything posted before it; only for attached loops.</summary>
        public void LoopBarrier()
        {
            if (PostToLoop == null)
                return;
            var ran = new ManualResetEventSlim(false);
            PostToLoop(() => ran.Set());
            ran.Wait();
        }

        public void Dispose() => Owner?.Dispose();
    }

    /// <summary>One check per Shutdown path, run against each scheduler (semantics-cs.md 3.2, 3.3, 3.6-3.8, 3.11, 3.17; semantics.md 11.15-11.17).</summary>
    static class ShutdownPaths
    {
        // Path A: Shutdown requested from another thread while S is idle.
        public static void IdleFromOtherThread(Func<ShutdownSubject> make)
        {
            using var log = new Log();
            using var x = make();
            var reg = new Register<int>(0);
            var c = new RunCounter();
            var first = new ManualResetEventSlim(false);
            var reactor = new Reactor(x.S);
            reactor.Add(() =>
            {
                var unused = reg.Value;
                c.Hit();
                first.Set();
            });
            first.Wait();

            x.S.Shutdown();
            x.WaitFinished();

            Assert.Null(Scheduler.ForThread(x.T));
            Assert.Null(reactor.Add(c.Hit));
            reg.Value = 1;
            x.LoopBarrier();
            Assert.Equal(1, c.N);
            x.AssertLoopAfterShutdown();
            Assert.Equal(0, log.Count);
        }

        // Path B: Shutdown requested from another thread while an item runs on S, with an action and a run queued behind it.
        public static void WhileRunningFromOtherThread(Func<ShutdownSubject> make)
        {
            using var log = new Log();
            using var x = make();
            var reg = new Register<int>(0);
            var c = new RunCounter();
            var first = new ManualResetEventSlim(false);
            new Reactor(x.S).Add(() =>
            {
                var unused = reg.Value;
                c.Hit();
                first.Set();
            });
            first.Wait();

            var entered = new ManualResetEventSlim(false);
            var release = new ManualResetEventSlim(false);
            Scheduler seen = null;
            bool itemFinished = false;
            x.S.Queue(() =>
            {
                entered.Set();
                release.Wait();
                seen = Scheduler.Current;
                itemFinished = true;
            });
            entered.Wait();
            bool queuedRan = false;
            x.S.Queue(() => queuedRan = true);
            reg.Value = 1;

            x.S.Shutdown(); // a request: returns while the item still runs
            release.Set();
            x.WaitFinished();

            Assert.True(itemFinished);
            Assert.Same(x.S, seen);
            x.LoopBarrier();
            Assert.False(queuedRan);
            Assert.Equal(1, c.N);
            Assert.Null(Scheduler.ForThread(x.T));
            x.AssertLoopAfterShutdown();
            Assert.Equal(0, log.Count);
        }

        // Path C: a reaction on S requests the shutdown of S itself.
        public static void FromOwnReaction(Func<ShutdownSubject> make)
        {
            using var log = new Log();
            using var x = make();
            var done = new ManualResetEventSlim(false);
            Exception error = null;
            Scheduler currentAfter = null;
            bool rest = false, queuedBefore = false, queuedAfter = false;
            var reactor = new Reactor(x.S);
            reactor.Add(() =>
            {
                x.S.Queue(() => queuedBefore = true);
                try
                {
                    x.S.Shutdown();
                }
                catch (Exception ex)
                {
                    error = ex;
                }

                x.S.Queue(() => queuedAfter = true);
                currentAfter = Scheduler.Current;
                rest = true;
                done.Set();
            });
            done.Wait();
            x.WaitFinished();

            Assert.Null(error);
            Assert.True(rest);
            // Created loop: finishes when the running item returns, so S is still installed (cs3.6, s11.16).
            // Attached loop: finishes at once, so S is already removed inside the reaction (cs3.8).
            if (x.OwnsLoop)
                Assert.Same(x.S, currentAfter);
            else
                Assert.Null(currentAfter);
            x.LoopBarrier();
            Assert.False(queuedBefore);
            Assert.False(queuedAfter);
            Assert.Null(reactor.Add(() => { }));
            Assert.Null(Scheduler.ForThread(x.T));
            x.AssertLoopAfterShutdown();
            Assert.Equal(0, log.Count);
        }

        // Path D: after the shutdown has finished: a further Shutdown, Queue, a new reactor and Run.
        public static void AfterFinished(Func<ShutdownSubject> make)
        {
            using var log = new Log();
            using var x = make();
            x.S.Shutdown();
            x.S.Shutdown();
            x.WaitFinished();

            x.S.Shutdown();
            bool queued = false, ran = false;
            x.S.Queue(() => queued = true);
            var c = new RunCounter();
            Assert.Null(new Reactor(x.S).Add(c.Hit));
            Assert.Throws<ReactiveException>(() => x.S.Run(() => ran = true));
            Assert.Throws<ReactiveException>(() => x.S.Run(() => 1));
            x.LoopBarrier();
            Assert.False(queued);
            Assert.False(ran);
            Assert.Equal(0, c.N);
            Assert.Null(Scheduler.ForThread(x.T));
            Assert.Equal(0, log.Count);
        }

        // Path E: Run from another thread while the shutdown is under way; the action never runs, Run throws.
        public static void RunDuringShutdown(Func<ShutdownSubject> make)
        {
            using var log = new Log();
            using var x = make();
            var entered = new ManualResetEventSlim(false);
            var release = new ManualResetEventSlim(false);
            x.S.Queue(() =>
            {
                entered.Set();
                release.Wait();
            });
            entered.Wait();
            x.S.Shutdown();

            bool ran = false;
            Exception thrown = null;
            var caller = new Thread(() =>
            {
                try
                {
                    x.S.Run(() => ran = true);
                }
                catch (Exception ex)
                {
                    thrown = ex;
                }
            }) { IsBackground = true };
            caller.Start();
            release.Set();
            caller.Join();
            x.WaitFinished();

            Assert.IsType<ReactiveException>(thrown);
            Assert.False(ran);
            Assert.Equal(0, log.Count);
        }
    }

    public class ShutdownPathTests : AcceptanceTest
    {
        // ---- Path A: idle, requested from another thread
        [Fact(DisplayName = "cs3.8-15 Thread: idle Shutdown finishes")]
        public void Rule_3_8_15_ThreadIdle()
        {
            ShutdownPaths.IdleFromOtherThread(ShutdownSubject.Thread_);
        }

        [Fact(DisplayName = "cs3.8-16 Dispatcher new: idle Shutdown")]
        public void Rule_3_8_16_DispatcherNewIdle()
        {
            ShutdownPaths.IdleFromOtherThread(ShutdownSubject.DispatcherNew);
        }

        [Fact(DisplayName = "cs3.8-17 Dispatcher attached: idle Shutdown")]
        public void Rule_3_8_17_DispatcherAttachedIdle()
        {
            ShutdownPaths.IdleFromOtherThread(ShutdownSubject.DispatcherAttached);
        }

        [Fact(DisplayName = "cs3.8-18 WinForms new: idle Shutdown")]
        public void Rule_3_8_18_WinFormsNewIdle()
        {
            ShutdownPaths.IdleFromOtherThread(ShutdownSubject.WinFormsNew);
        }

        [Fact(DisplayName = "cs3.8-19 WinForms attached: idle Shutdown")]
        public void Rule_3_8_19_WinFormsAttachedIdle()
        {
            ShutdownPaths.IdleFromOtherThread(ShutdownSubject.WinFormsAttached);
        }

        // ---- Path B: while an item runs, requested from another thread
        [Fact(DisplayName = "cs3.8-20 Thread: Shutdown while item runs")]
        public void Rule_3_8_20_ThreadRunning()
        {
            ShutdownPaths.WhileRunningFromOtherThread(ShutdownSubject.Thread_);
        }

        [Fact(DisplayName = "cs3.8-21 Dispatcher new: while item runs")]
        public void Rule_3_8_21_DispatcherNewRunning()
        {
            ShutdownPaths.WhileRunningFromOtherThread(ShutdownSubject.DispatcherNew);
        }

        [Fact(DisplayName = "cs3.8-22 Dispatcher attached: item runs")]
        public void Rule_3_8_22_DispatcherAttachedRunning()
        {
            ShutdownPaths.WhileRunningFromOtherThread(ShutdownSubject.DispatcherAttached);
        }

        [Fact(DisplayName = "cs3.8-23 WinForms new: while item runs")]
        public void Rule_3_8_23_WinFormsNewRunning()
        {
            ShutdownPaths.WhileRunningFromOtherThread(ShutdownSubject.WinFormsNew);
        }

        [Fact(DisplayName = "cs3.8-24 WinForms attached: item runs")]
        public void Rule_3_8_24_WinFormsAttachedRunning()
        {
            ShutdownPaths.WhileRunningFromOtherThread(ShutdownSubject.WinFormsAttached);
        }

        // ---- Path C: from a reaction on the scheduler itself
        [Fact(DisplayName = "cs3.8-25 Thread: Shutdown in own reaction")]
        public void Rule_3_8_25_ThreadOwnReaction()
        {
            ShutdownPaths.FromOwnReaction(ShutdownSubject.Thread_);
        }

        [Fact(DisplayName = "cs3.8-26 Dispatcher new: own reaction")]
        public void Rule_3_8_26_DispatcherNewOwnReaction()
        {
            ShutdownPaths.FromOwnReaction(ShutdownSubject.DispatcherNew);
        }

        [Fact(DisplayName = "cs3.8-27 Dispatcher attached: own reaction")]
        public void Rule_3_8_27_DispatcherAttachedOwnReaction()
        {
            ShutdownPaths.FromOwnReaction(ShutdownSubject.DispatcherAttached);
        }

        [Fact(DisplayName = "cs3.8-28 WinForms new: own reaction")]
        public void Rule_3_8_28_WinFormsNewOwnReaction()
        {
            ShutdownPaths.FromOwnReaction(ShutdownSubject.WinFormsNew);
        }

        [Fact(DisplayName = "cs3.8-29 WinForms attached: own reaction")]
        public void Rule_3_8_29_WinFormsAttachedOwnReaction()
        {
            ShutdownPaths.FromOwnReaction(ShutdownSubject.WinFormsAttached);
        }

        // ---- Path D: after the shutdown finished
        [Fact(DisplayName = "cs3.8-30 Thread: after finish all refused")]
        public void Rule_3_8_30_ThreadAfterFinished()
        {
            ShutdownPaths.AfterFinished(ShutdownSubject.Thread_);
        }

        [Fact(DisplayName = "cs3.8-31 Dispatcher new: after finish")]
        public void Rule_3_8_31_DispatcherNewAfterFinished()
        {
            ShutdownPaths.AfterFinished(ShutdownSubject.DispatcherNew);
        }

        [Fact(DisplayName = "cs3.8-32 Dispatcher attached: after finish")]
        public void Rule_3_8_32_DispatcherAttachedAfterFinished()
        {
            ShutdownPaths.AfterFinished(ShutdownSubject.DispatcherAttached);
        }

        [Fact(DisplayName = "cs3.8-33 WinForms new: after finish")]
        public void Rule_3_8_33_WinFormsNewAfterFinished()
        {
            ShutdownPaths.AfterFinished(ShutdownSubject.WinFormsNew);
        }

        [Fact(DisplayName = "cs3.8-34 WinForms attached: after finish")]
        public void Rule_3_8_34_WinFormsAttachedAfterFinished()
        {
            ShutdownPaths.AfterFinished(ShutdownSubject.WinFormsAttached);
        }

        // ---- Path E: Run while the shutdown is under way (cs3.17)
        [Fact(DisplayName = "cs3.17-01 Thread: Run during shutdown throws")]
        public void Rule_3_17_01_ThreadRunDuringShutdown()
        {
            ShutdownPaths.RunDuringShutdown(ShutdownSubject.Thread_);
        }

        [Fact(DisplayName = "cs3.17-02 Dispatcher new: Run in shutdown")]
        public void Rule_3_17_02_DispatcherNewRunDuringShutdown()
        {
            ShutdownPaths.RunDuringShutdown(ShutdownSubject.DispatcherNew);
        }

        [Fact(DisplayName = "cs3.17-03 Dispatcher attached: Run in shutdown")]
        public void Rule_3_17_03_DispatcherAttachedRunDuringShutdown()
        {
            ShutdownPaths.RunDuringShutdown(ShutdownSubject.DispatcherAttached);
        }

        [Fact(DisplayName = "cs3.17-04 WinForms new: Run in shutdown")]
        public void Rule_3_17_04_WinFormsNewRunDuringShutdown()
        {
            ShutdownPaths.RunDuringShutdown(ShutdownSubject.WinFormsNew);
        }

        [Fact(DisplayName = "cs3.17-05 WinForms attached: Run in shutdown")]
        public void Rule_3_17_05_WinFormsAttachedRunDuringShutdown()
        {
            ShutdownPaths.RunDuringShutdown(ShutdownSubject.WinFormsAttached);
        }
    }
}
