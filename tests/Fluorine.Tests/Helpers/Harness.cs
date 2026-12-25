using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace Fluorine;

public static class Harness
{
    public const int TimeoutMs = 5000;

    public const int Stress = 10000;

    public static ThreadScheduler Create()
    {
        return ThreadScheduler.CreateNew("acceptance");
    }

    public static void Barrier(Scheduler scheduler)
    {
        var evt = new ManualResetEvent(false);
        scheduler.Queue(() => evt.Set());
        Wait(evt, "Barrier");
    }

    public static void Barrier2(Scheduler scheduler)
    {
        Barrier(scheduler);
        Barrier(scheduler);
    }

    public static Thread ThreadOf(Scheduler scheduler)
    {
        Thread thread = null;
        var evt = new ManualResetEvent(false);
        scheduler.Queue(() =>
        {
            thread = Thread.CurrentThread;
            evt.Set();
        });
        Wait(evt, "ThreadOf");
        return thread;
    }

    public static Hold Gate(Scheduler scheduler)
    {
        var entered = new ManualResetEvent(false);
        var release = new ManualResetEvent(false);
        scheduler.Queue(() =>
        {
            entered.Set();
            release.WaitOne();
        });
        Wait(entered, "scheduler gate");
        return new Hold(release);
    }

    public static void Wait(WaitHandle handle, string what)
    {
        Wait(handle, TimeoutMs, what);
    }

    public static void Wait(WaitHandle handle, int timeoutMs, string what)
    {
        if (!handle.WaitOne(timeoutMs))
            throw new TimeoutException($"{what} timed out after {timeoutMs} ms.");
    }

    /// <summary>
    /// Observes that <paramref name="thread"/> has entered a wait. Used when a shutdown
    /// caller must be known to have requested shutdown before a gate opens. The library
    /// has no public shutting-down flag. This spins; it does not sleep.
    /// </summary>
    public static void WaitUntilBlocked(Thread thread, ManualResetEvent started)
    {
        Wait(started, "shutdown caller start");
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < TimeoutMs)
        {
            var state = thread.ThreadState;
            if ((state & System.Threading.ThreadState.WaitSleepJoin) != 0)
                return;
            Thread.SpinWait(80);
        }
        throw new TimeoutException("Shutdown caller did not block.");
    }

    public static Thread CallShutdown(Scheduler scheduler, ManualResetEvent started, ManualResetEvent returned)
    {
        var thread = new Thread(() =>
        {
            started.Set();
            scheduler.Shutdown();
            returned?.Set();
        })
        {
            IsBackground = true
        };
        thread.Start();
        return thread;
    }

    public static Scheduler Scheduler(this Thread t) 
        => Fluorine.Scheduler.All.FirstOrDefault(a => a._thread == t);
}