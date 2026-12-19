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
/// has finished, the thread ends. See semantics-cs.md 4.1–4.3.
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
    // Guarded by lock (this).
    readonly TimedQueue _queue = new();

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
                created?.CompleteShutdown();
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
    /// scheduler keeps running. See semantics-cs.md 4.2a.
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

    /// <inheritdoc/>
    public override void Queue(Action action)
    {
        if (action == null)
            return;
        long now = Now;
        lock (this)
        {
            if (IsFinishing)
                return;
            _queue.AddAction(action, now);
            Monitor.Pulse(this);
        }
    }

    /// <inheritdoc/>
    public override void Queue(TimeSpan delay, Action action)
    {
        if (action == null)
            return;
        long due = Later(delay);
        lock (this)
        {
            if (IsFinishing)
                return;
            _queue.AddAction(action, due);
            Monitor.Pulse(this);
        }
    }

    internal override void ModifyQueuePos(Reaction reaction, TimingChange change)
    {
        lock (this)
        {
            if (IsFinishing)
                return;
            if (!_queue.ModifyQueuePos(reaction, change))
                return;
            // The loop may be waiting for a later item, or for an empty queue.
            Monitor.Pulse(this);
        }
    }

    /// <inheritdoc/>
    protected override bool TryStartRun(Reaction reaction, long now)
    {
        lock (this)
            return _queue.TryStartRun(reaction, now);
    }

    /// <summary>
    /// Requests the shutdown of this scheduler and wakes its loop, which ends the thread once the item that is
    /// running has returned. It does not wait. See <see cref="Scheduler.Shutdown"/>.
    /// </summary>
    public override void Shutdown()
    {
        if (RequestShutdown())
            if (!IsCurrentScheduler)
                lock (this)
                    Monitor.PulseAll(this);
    }

    /// <inheritdoc/>
    protected override void CompleteShutdown()
    {
        lock (this)
            _queue.Clear();
        base.CompleteShutdown();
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

        CompleteShutdown();
    }

    // One item per call, in its own frame. While the loop waits for the next item, no stack
    // slot still refers to the previous one, so a finished run does not keep its reaction and
    // that reaction's reactor reachable (semantics.md 12.13). A local in RunLoop itself can
    // stay reported live by the JIT, in Debug builds, even after it is set to null.
    [MethodImpl(MethodImplOptions.NoInlining)]
    bool RunNext()
    {
        Reaction reaction = null;
        Action action = null;
        lock (this)
        {
            while (!IsFinishing)
            {
                if (_queue.IsEmpty)
                {
                    Monitor.Wait(this);
                    continue;
                }

                long now = Now;
                if (!_queue.TryDequeueDue(now, out reaction, out action, out long nextDue))
                {
                    // Not due yet. A pulse (a new or moved item, or shutdown) wakes the wait early.
                    ulong wait = unchecked((ulong)nextDue - (ulong)now);
                    Monitor.Wait(this, (int)Math.Min(wait, (ulong)int.MaxValue));
                    continue;
                }
                break;
            }

            if (IsFinishing)
                return false;
        }

        if (reaction != null)
            Run(reaction);
        else
            Reactive.SafeInvoke(action);
        return true;
    }
}
