using System;
using System.Threading;

namespace Fluorine;

/// <summary>
/// A scheduler without a thread of its own. It runs its queued items strictly one at a time, in order, and each
/// item runs as a task on the .NET thread pool, so consecutive items may run on different threads.
/// </summary>
/// <remarks>
/// <para>While an item runs, <see cref="Scheduler.Current"/> is this scheduler on the thread that runs it, so
/// <c>new Reactor()</c> inside an item belongs to it. It follows the same rules as every other scheduler:
/// queueing, reactions, timed runs, <see cref="Scheduler.Run(System.Action)"/> and shutdown work as usual.
/// Delayed items wait via a <see cref="Timer"/> rather than holding a pool thread. At most one pooled scheduler
/// exists at a time. Blocking inside an item, for example by calling <see cref="Scheduler.Run(System.Action)"/>
/// on another scheduler, holds a pool thread.</para>
/// </remarks>
/// <example>
/// <code>
/// var pool = PooledScheduler.CreateNew("work");
/// var reactor = new Reactor(pool);
/// reactor.Add(() =&gt; Console.WriteLine(total.Value));
/// </code>
/// </example>
public class PooledScheduler : Scheduler
{
    static readonly WaitCallback Pump = state => ((PooledScheduler)state).RunOne();
    static readonly TimerCallback Wakeup = state => ((PooledScheduler)state).OnTimer();

    // All queue, timer, and scheduling state below is guarded by lock (this).
    readonly TimedQueue _timedQueue = new();
    readonly Timer _timer;

    // True while a pool task is queued or running for this scheduler. Guarantees one item at a time.
    bool _scheduled;
    bool _shutdownDone;
    bool _timerDisposed;

    /// <summary>
    /// Creates a pooled scheduler named <paramref name="name"/> for a derived class. It counts as the one
    /// pooled scheduler, so <see cref="CreateNew(string)"/> throws <see cref="ReactiveException"/> while it exists.
    /// </summary>
    /// <param name="name">The name of the scheduler.</param>
    protected PooledScheduler(string name)
    {
        Name = name;
        _timer = new Timer(Wakeup, this, Timeout.Infinite, Timeout.Infinite);
    }

    // Set when a pooled scheduler is present
    private static PooledScheduler TheOneAndOnly;

    /// <inheritdoc/>
    protected override void Install()
    {
        if (TheOneAndOnly != null)
            throw new ReactiveException("Cannot create two pool schedulers");
        TheOneAndOnly = this;
        All.Add(this);
    }

    /// <inheritdoc/>
    protected override void Uninstall()
    {
        base.Uninstall();
        TheOneAndOnly = null;
    }

    /// <summary>The name given to <see cref="CreateNew"/>, shown in logs and debuggers.</summary>
    public string Name { get; private set; }

    /// <summary>Returns <see cref="Name"/>.</summary>
    public override string ToString() => Name;

    /// <summary>
    /// Creates a scheduler that runs its items on the thread pool, one at a time. No thread is started or bound.
    /// </summary>
    /// <param name="name">The name of the scheduler, shown in logs and debuggers.</param>
    /// <returns>The running scheduler.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null or empty.</exception>
    /// <exception cref="ReactiveException">A pooled scheduler already exists and has not finished its shutdown.</exception>
    public static PooledScheduler CreateNew(string name)
    {
        ValidateSchedulerName(name);
        return new PooledScheduler(name);
    }

    /// <summary>
    /// Adds <paramref name="action"/> to the queue and makes sure a pool task is going to run it. Work that
    /// arrives after the shutdown began is dropped.
    /// </summary>
    /// <param name="action">The work to run on this scheduler. Null does nothing.</param>
    public override void Queue(Action action)
    {
        if (action == null)
            return;
        long now = Now;
        bool startPump;
        lock (this)
        {
            if (IsFinishing)
                return;
            _timedQueue.AddAction(action, now);
            startPump = ScheduleLocked(now);
        }
        if (startPump)
            Start();
    }

    /// <inheritdoc/>
    public override void Queue(TimeSpan delay, Action action)
    {
        if (action == null)
            return;
        long now = Now;
        long due = Later(now, delay);
        bool startPump;
        lock (this)
        {
            if (IsFinishing)
                return;
            _timedQueue.AddAction(action, due);
            startPump = ScheduleLocked(now);
        }
        if (startPump)
            Start();
    }

    internal override void ModifyQueuePos(Reaction reaction, TimingChange change)
    {
        bool startPump;
        lock (this)
        {
            if (IsFinishing)
                return;
            if (!_timedQueue.ModifyQueuePos(reaction, change))
                return;
            startPump = ScheduleLocked(Now);
        }
        if (startPump)
            Start();
    }
    
    // Must be called under lock (this) when !IsFinishing.
    // Returns true if the caller must start a pool task after releasing the lock.
    bool ScheduleLocked(long now)
    {
        if (_scheduled)
            return false;

        if (!_timedQueue.TryPeekDue(out long due))
        {
            if (!_timerDisposed)
                _timer.Change(Timeout.Infinite, Timeout.Infinite);
            return false;
        }

        if (due <= now)
        {
            if (!_timerDisposed)
                _timer.Change(Timeout.Infinite, Timeout.Infinite);
            _scheduled = true;
            return true;
        }

        // Not due yet: arm the timer for the remaining wait without holding a pool thread.
        // Clamped to int.MaxValue - 1 so Timer.Change never overflows or receives Timeout.Infinite (-1);
        // if it wakes early (clamp, OS jitter, or fake clock), OnTimer simply re-arms for the remainder.
        if (!_timerDisposed)
        {
            ulong wait = unchecked((ulong)due - (ulong)now);
            int delay = (int)Math.Min(wait, (ulong)(int.MaxValue - 1));
            _timer.Change(delay, Timeout.Infinite);
        }
        return false;
    }

    void OnTimer()
    {
        bool startPump;
        lock (this)
        {
            if (IsFinishing)
                return;
            startPump = ScheduleLocked(Now);
        }
        if (startPump)
            Start();
    }

    void Start() => ThreadPool.UnsafeQueueUserWorkItem(Pump, this);

    // One item per pool task. Items are chained: the next task starts only after this one has finished.
    void RunOne()
    {
        var previous = SwapCurrent(this);
        try
        {
            Reaction reaction = null;
            Action action = null;
            bool finishing;
            lock (this)
            {
                finishing = IsFinishing;
                if (!finishing)
                    _timedQueue.TryDequeueDue(Now, out reaction, out action, out _);
            }

            // If we get the item here from the queue we can immediatelly start it, The dequeue 
            // Here we can just start it straight away and run it. What can the new state be here
            if (!finishing)
            {
                if (reaction != null)
                    Run(reaction);
                else if (action != null)
                    RunWhenNotShuttingDown(action);
            }

            // A shutdown was requested: finish it here, on the logical thread, after the item.
            if (IsFinishing)
                CompleteShutdown();
        }
        finally
        {
            SwapCurrent(previous);
            bool startPump;
            lock (this)
            {
                _scheduled = false;
                if (IsFinishing)
                {
                    // If Shutdown() raced in after the check in try above, CompleteShutdown()
                    // has not run yet; schedule one more pump to complete it on the logical thread.
                    if (!_shutdownDone)
                    {
                        _scheduled = true;
                        startPump = true;
                    }
                    else
                    {
                        startPump = false;
                    }
                }
                else
                {
                    startPump = ScheduleLocked(Now);
                }
            }
            if (startPump)
                Start();
        }
    }

    /// <summary>
    /// Requests the shutdown of this scheduler and returns without waiting. Items that are still queued do not
    /// run; the item that is running finishes, and the shutdown finishes after it. See <see cref="Scheduler.Shutdown"/>.
    /// </summary>
    public override void Shutdown()
    {
        if (!RequestShutdown()) return;
        if (IsCurrentScheduler) return; // inside one of our items: RunOne completes it after the item
        bool startPump;
        lock (this)
        {
            if (!_timerDisposed)
                _timer.Change(Timeout.Infinite, Timeout.Infinite);
            if (!_scheduled && !_shutdownDone)
            {
                _scheduled = true;
                startPump = true;
            }
            else
            {
                startPump = false;
            }
        }
        if (startPump)
            Start();
    }

    /// <inheritdoc/>
    protected override void CompleteShutdown()
    {
        lock (this)
        {
            _shutdownDone = true;
            _timedQueue.Clear();
            if (!_timerDisposed)
            {
                _timerDisposed = true;
                _timer.Dispose();
            }
        }
        base.CompleteShutdown();
    }
}
