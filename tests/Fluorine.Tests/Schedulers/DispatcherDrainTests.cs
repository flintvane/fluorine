using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows.Threading;
using Xunit;

namespace Fluorine;

/// <summary>
/// DispatcherScheduler drains every due item that fits in one short dispatcher turn, then yields.
/// These tests cover that batch, the yield, shutdown mid-drain, nested pumps, the timer and reachability.
/// </summary>
public class DispatcherDrainTests : AcceptanceTest
{
    [Fact(DisplayName = "Dispatcher drains a burst in order in one turn")]
    public void BurstRunsInOrderBeforeALaterDispatcherOperation()
    {
        using var loop = DispatcherLoop.Start();
        const int count = 100;
        var seen = new int[count];
        int next = 0;
        int completed = 0;
        int counting = 0;
        DispatcherHookEventHandler onCompleted = (_, _) =>
        {
            if (Volatile.Read(ref counting) == 1)
                Interlocked.Increment(ref completed);
        };
        loop.Dispatcher.Invoke(() => loop.Dispatcher.Hooks.OperationCompleted += onCompleted);
        var entered = new ManualResetEvent(false);
        var release = new ManualResetEvent(false);
        try
        {
            loop.Dispatcher.BeginInvoke(new Action(() =>
            {
                entered.Set();
                release.WaitOne();
            }));
            Harness.Wait(entered, "dispatcher held");

            for (int i = 0; i < count; i++)
            {
                int n = i;
                loop.Scheduler.Queue(() => seen[Interlocked.Increment(ref next) - 1] = n);
            }

            var marker = new ManualResetEvent(false);
            loop.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => marker.Set()));
            Volatile.Write(ref counting, 1);
            release.Set();
            Harness.Wait(marker, "marker behind the burst");
            Volatile.Write(ref counting, 0);

            Assert.Equal(count, next);
            for (int i = 0; i < count; i++)
                Assert.Equal(i, seen[i]);
            // One turn for the gate, one for the burst, one for the marker. The old loop posted a turn per item.
            Assert.True(completed < 20, "dispatcher operations during the burst: " + completed);
        }
        finally
        {
            release.Set();
            loop.Dispatcher.Invoke(() => loop.Dispatcher.Hooks.OperationCompleted -= onCompleted);
        }
    }

    [Fact(DisplayName = "Dispatcher drain yields so same-priority input can run")]
    public void SlowDrainYieldsToANormalPriorityOperation()
    {
        using var loop = DispatcherLoop.Start();
        int ran = 0;
        int atMarker = -1;
        var marker = new ManualResetEvent(false);
        var done = new ManualResetEvent(false);
        loop.Scheduler.Queue(() =>
        {
            Interlocked.Increment(ref ran);
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                atMarker = Volatile.Read(ref ran);
                marker.Set();
            }));
            Burn(30);
        });
        for (int i = 0; i < 4; i++)
            loop.Scheduler.Queue(() =>
            {
                Burn(30);
                Interlocked.Increment(ref ran);
            });
        loop.Scheduler.Queue(() => done.Set());

        Harness.Wait(marker, "yield marker");
        Harness.Wait(done, "drain finished");
        Assert.Equal(5, Volatile.Read(ref ran));
        Assert.InRange(atMarker, 1, 4);
    }

    [Fact(DisplayName = "Dispatcher shutdown during a drain drops the items still queued")]
    public void ShutdownDuringDrainDoesNotRunTheRest()
    {
        using var loop = DispatcherLoop.Start();
        var entered = new ManualResetEvent(false);
        var release = new ManualResetEvent(false);
        int ran = 0;
        try
        {
            loop.Scheduler.Queue(() =>
            {
                entered.Set();
                release.WaitOne();
            });
            loop.Scheduler.Queue(() => Interlocked.Increment(ref ran));
            loop.Scheduler.Queue(() => Interlocked.Increment(ref ran));
            Harness.Wait(entered, "item entered");
            loop.Scheduler.Shutdown();
            release.Set();
            loop.Scheduler.WaitUntilFinished();
            Assert.Equal(0, ran);
        }
        finally
        {
            release.Set();
        }
    }

    [Fact(DisplayName = "Dispatcher chain runs in order without a nested reaction")]
    public void ChainOfReactionsRunsInOrder()
    {
        using var log = new Log();
        using var loop = DispatcherLoop.Start();
        const int depth = 10;
        var regs = new Register<int>[depth];
        for (int i = 0; i < depth; i++)
            regs[i] = new Register<int>(0);

        var order = new int[depth];
        int recorded = 0;
        int seen = 0;
        var reactor = new Reactor(loop.Scheduler);
        for (int i = 0; i < depth - 1; i++)
        {
            int index = i;
            reactor.Add(() =>
            {
                regs[index + 1].Value = regs[index].Value;
                order[Interlocked.Increment(ref recorded) - 1] = index;
            });
        }

        reactor.Add(() =>
        {
            order[Interlocked.Increment(ref recorded) - 1] = depth - 1;
            Volatile.Write(ref seen, regs[depth - 1].Value);
        });
        Harness.Barrier(loop.Scheduler);
        log.Clear();
        Interlocked.Exchange(ref recorded, 0);

        regs[0].Value = 1;
        WaitUntil.True(() => Volatile.Read(ref seen) == 1, "chain");
        Harness.Barrier(loop.Scheduler);

        Assert.Equal(0, log.Count);
        Assert.Equal(depth, Volatile.Read(ref recorded));
        for (int i = 0; i < depth; i++)
            Assert.Equal(i, order[i]);
    }

    [Fact(DisplayName = "Dispatcher action exception does not drop the next item")]
    public void ExceptionFromAnActionDoesNotStrandTheNextItem()
    {
        using var log = new Log();
        using var loop = DispatcherLoop.Start();
        int ran = 0;
        loop.Scheduler.Queue(() => throw new InvalidOperationException("boom"));
        loop.Scheduler.Queue(() => Interlocked.Increment(ref ran));
        Harness.Barrier(loop.Scheduler);
        Assert.Equal(1, ran);
        Assert.Equal(1, log.Count);
        Assert.IsType<InvalidOperationException>(log.Snapshot()[0]);
    }

    [Fact(DisplayName = "Dispatcher nested pump runs the queued action once")]
    public void NestedPumpRunsQueuedActionOnceAndDoesNotStrandTheQueue()
    {
        using var loop = DispatcherLoop.Start();
        int runs = 0;
        bool ranInside = false;
        bool inPump = false;
        var done = new ManualResetEvent(false);
        loop.Scheduler.Queue(() =>
        {
            loop.Scheduler.Queue(() =>
            {
                ranInside = inPump;
                Interlocked.Increment(ref runs);
            });
            inPump = true;
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            inPump = false;
            done.Set();
        });
        Harness.Wait(done, "pump returned");
        Harness.Barrier(loop.Scheduler);
        Assert.Equal(1, runs);
        Assert.True(ranInside);
    }

    [Fact(DisplayName = "Dispatcher pump runs work queued from another thread")]
    public void NestedPumpRunsWorkQueuedFromAnotherThread()
    {
        using var loop = DispatcherLoop.Start();
        var pumping = new ManualResetEvent(false);
        var ran = new ManualResetEvent(false);
        bool inPump = false;
        bool ranInside = false;
        Exception error = null;
        loop.Scheduler.Queue(() =>
        {
            try
            {
                var frame = new DispatcherFrame();
                var started = Stopwatch.StartNew();
                Action poll = null;
                poll = () =>
                {
                    if (ran.WaitOne(0) || started.ElapsedMilliseconds > 2000)
                        frame.Continue = false;
                    else
                        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, poll);
                };
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, poll);
                inPump = true;
                pumping.Set();
                Dispatcher.PushFrame(frame);
                inPump = false;
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        Harness.Wait(pumping, "pump entered");
        loop.Scheduler.Queue(() =>
        {
            ranInside = inPump;
            ran.Set();
        });
        Harness.Wait(ran, "work during pump");
        Harness.Barrier(loop.Scheduler);
        Assert.Null(error);
        Assert.True(ranInside);
    }

    [Fact(DisplayName = "Dispatcher timer waits out a delay and runs the earlier item first")]
    public void TimerRunsTheEarlierDelayFirst()
    {
        using var loop = DispatcherLoop.Start();
        int early = 0;
        int late = 0;
        var earlyDone = new ManualResetEvent(false);
        var lateDone = new ManualResetEvent(false);
        loop.Scheduler.Queue(TimeSpan.FromMilliseconds(400), () =>
        {
            Interlocked.Exchange(ref late, 1);
            lateDone.Set();
        });
        loop.Scheduler.Queue(TimeSpan.FromMilliseconds(80), () =>
        {
            Interlocked.Exchange(ref early, 1);
            earlyDone.Set();
        });
        Harness.Barrier(loop.Scheduler);
        Assert.Equal(0, Volatile.Read(ref early));
        Assert.Equal(0, Volatile.Read(ref late));
        Harness.Wait(earlyDone, "early delay");
        Assert.Equal(1, Volatile.Read(ref early));
        Assert.Equal(0, Volatile.Read(ref late));
        Harness.Wait(lateDone, "late delay");
        Assert.Equal(1, Volatile.Read(ref late));
    }

    [DebugOnlyFact(DisplayName = "Dispatcher idle loop does not hold a finished run")]
    public void IdleDispatcherDoesNotKeepWeakReactorOfFinishedRunAlive()
    {
        using var loop = DispatcherLoop.Start();
        var counter = new RunCounter();
        var weak = MakeWeakReactor(loop.Scheduler, counter);
        WaitUntil.True(() => counter.N == 1, "first run");
        Harness.Barrier(loop.Scheduler);
        GcHelper.WaitUntilCollected(weak, "dispatcher weak reactor of a finished run");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference MakeWeakReactor(Scheduler scheduler, RunCounter counter)
    {
        var reactor = new Reactor(scheduler, false);
        var own = new Register<int>(0);
        reactor.Add(() =>
        {
            var unused = own.Value;
            counter.Hit();
        });
        return new WeakReference(reactor);
    }

    static void Burn(int milliseconds)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < milliseconds)
            Thread.SpinWait(80);
    }
}
