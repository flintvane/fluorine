using System;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Fluorine;

/// <summary>
/// A scheduler with its own background thread and event loop. Use it for reactions and work that should
/// stay off the UI thread, such as I/O or heavy computations.
/// </summary>
/// <remarks>
/// Create it with <see cref="CreateNew(string)"/>. Queueing never blocks. After <see cref="Scheduler.Shutdown"/>
/// has finished, the thread ends.
/// </remarks>
/// <example>
/// <code>
/// var worker = ThreadScheduler.CreateNew("worker", () =&gt; Console.WriteLine("worker is up"));
/// var reactor = new Reactor(worker);
/// reactor.Computed(total, () =&gt; prices.Values.Sum());
/// </code>
/// </example>
public sealed class ThreadScheduler : Scheduler
{
    /// <inheritdoc/>
    protected override MonitorSchedulerKind SchedulerKind => MonitorSchedulerKind.Thread;
    /// <summary>
    /// Starts a new thread named <paramref name="name"/> with a running loop and a scheduler on it.
    /// </summary>
    /// <param name="name">The thread name, shown in logs and debuggers.</param>
    /// <returns>The running scheduler.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null or empty. No thread is created.</exception>
    public static ThreadScheduler CreateNew(string name)
    {
        ValidateSchedulerName(name);

        Exception error = null;
        ThreadScheduler created = null;
        var ready = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            try
            {
                created = new ThreadScheduler();
                ready.Set();
                created.RunLoop();
            }
            catch (Exception ex)
            {
                error = ex;
                created?.FinishShutdown();
                ready.Set();
            }
        });
        thread.IsBackground = true;
        thread.Name = name;
        thread.Start();
        ready.Wait();
        return error != null ? throw error : created;
    }

    /// <summary>
    /// Starts a new thread as <see cref="CreateNew(string)"/> does, then runs <paramref name="a"/> on it with
    /// <see cref="Scheduler.Run(System.Action)"/> and returns when it has finished.
    /// </summary>
    /// <remarks>
    /// If the action throws, the exception reaches the caller of <c>CreateNew</c> and is not logged; the new
    /// scheduler keeps running.
    /// </remarks>
    /// <param name="name">The thread name, shown in logs and debuggers.</param>
    /// <param name="a">The action to run on the new thread, for example to create reactors there.</param>
    /// <returns>The running scheduler.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null or empty. No thread is created.</exception>
    public static ThreadScheduler CreateNew(string name, Action a)
    {
        var r = CreateNew(name);
        r.Run(a);
        return r;
    }

    // True only while this thread is inside Monitor.Wait. Guarded by lock (this).
    // OnQueueModified pulses only in that case: a pulse with no waiter does not
    // latch, and the runtime transition is wasted while an item runs or the loop
    // is between items. InitiateShutdown keeps PulseAll unconditional so a
    // shutdown wake-up cannot be missed across the park/unpark window.
    bool _waiting;

    /// <inheritdoc />
    protected override void OnQueueModified()
    {
        if (_waiting)
            Monitor.Pulse(this);
    }

    /// <inheritdoc/>
    protected override void InitiateShutdown()
    {
        if (IsCurrentScheduler) return;
        Monitor.PulseAll(this);
    }

    void RunLoop()
    {
        try
        {
            while (RunNext())
                ;
        }
        catch (Exception ex)
        {
            Reactive.OnUnhandledException(ex);
        }

        FinishShutdown();
    }

    // One item per call, in its own frame. While the loop waits for the next item, no stack
    // slot still refers to the previous one, so a finished run does not keep its reaction and
    // that reaction's reactor reachable (semantics.md 12.13). A local in RunLoop itself can
    // stay reported live by the JIT, in Debug builds, even after it is set to null.
    [MethodImpl(MethodImplOptions.NoInlining)]
    bool RunNext()
    {
        object exe;
        lock (this)
        {
            while (true)
            {
                if (IsFinishing)
                    return false;
                if (QueueEmpty)
                {
                    _waiting = true;
                    try
                    {
                        Monitor.Wait(this);
                    }
                    finally
                    {
                        _waiting = false;
                    }

                    continue;
                }

                var now = Now;
                exe = Dequeue(now, out var nextDue);
                if (exe == null)
                {
                    if (QueueEmpty)
                        continue;
                    // Not due yet. A pulse (a new or moved item, or shutdown) wakes the wait early.
                    var wait = unchecked((ulong)nextDue - (ulong)now);
                    _waiting = true;
                    try
                    {
                        Monitor.Wait(this, (int)Math.Min(wait, int.MaxValue));
                    }
                    finally
                    {
                        _waiting = false;
                    }

                    continue;
                }

                break;
            }
        }

        RunObject(exe);
        return true;
    }
}