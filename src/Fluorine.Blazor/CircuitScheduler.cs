using System;
using System.Threading;

namespace Fluorine;

/// <summary>
/// The scheduler of one Blazor Server circuit. Its items run on the circuit's renderer synchronization context
/// (the Dispatcher): one at a time, in order with Blazor's own events and renders, but on whatever pool thread
/// the dispatcher uses for that turn. A logical thread, not an OS thread.
/// </summary>
/// <remarks>
/// Like <see cref="PooledScheduler"/> it binds no thread: <see cref="Scheduler.Current"/> is set around each item
/// only. Created by DI (scoped, see AddFluorineServer) when a component first injects it, which happens on the
/// dispatcher, so that is where the context is captured. Disposed with the circuit's scope.
/// It honours timed runs: delayed items wait via a <see cref="Timer"/>, and the pump is posted to the
/// dispatcher only when an item is due.
/// </remarks>
internal sealed class CircuitScheduler : Scheduler, IDisposable
{
    static readonly SendOrPostCallback Pump = state => ((CircuitScheduler)state).RunOne();
    static readonly TimerCallback Wakeup = state => ((CircuitScheduler)state).OnTimer();
    static int _count;

    // Field initializers run before the base constructor, which installs the scheduler: fail before that.
    readonly SynchronizationContext _context = SynchronizationContext.Current
                                               ?? throw new ReactiveException("A circuit scheduler must be created on the circuit's dispatcher; inject it into a component");

    // All queue, timer, and scheduling state below is guarded by lock (this).
    readonly Timer _timer;

    // True while a pump is posted or running for this scheduler. Guarantees one item at a time.
    bool _scheduled;
    bool _shutdownDone;
    bool _timerDisposed;

    protected override MonitorSchedulerKind SchedulerKind => MonitorSchedulerKind.Blazor;

    internal CircuitScheduler() : this("circuit-" + Interlocked.Increment(ref _count))
    {
    }

    CircuitScheduler(string name) : base(name)
    {
        Name = name;
        _timer = new Timer(Wakeup, this, Timeout.Infinite, Timeout.Infinite);
    }

    public string Name { get; }

    public override string ToString() => Name;

    // Not bound to a thread: only announced, so Reactive.Shutdown reaches it.
    protected override void Install() => All.Add(this);

    // The logical-thread test: are we running inside the circuit's dispatcher?
    bool OnDispatcher => SynchronizationContext.Current == _context;

    protected internal override void Execute(Reaction reaction)
    {
        if (!OnDispatcher)
            throw new ReactiveException("A circuit scheduler can only execute on its circuit's dispatcher");
        var previous = SwapCurrent(this);
        try
        {
            base.Execute(reaction);
        }
        finally
        {
            SwapCurrent(previous);
        }
    }

    protected override void OnQueueModified()
    {
        if (ScheduleLocked(Now))
            Start();
    }

    // Must be called under lock (this) when !IsFinishing.
    // Returns true if the caller must post a pump after releasing the lock.
    bool ScheduleLocked(long now)
    {
        if (_scheduled)
            return false;

        if (!HasQueued(out var due))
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

        // Not due yet: arm the timer for the remaining wait without posting to the dispatcher.
        // Clamped to int.MaxValue - 1 so Timer.Change never overflows or receives Timeout.Infinite (-1);
        // if it wakes early (clamp, OS jitter, or fake clock), OnTimer simply re-arms for the remainder.
        if (!_timerDisposed)
        {
            var wait = unchecked((ulong)due - (ulong)now);
            var delay = (int)Math.Min(wait, (ulong)(int.MaxValue - 1));
            _timer.Change(delay, Timeout.Infinite);
        }

        return false;
    }

    // Runs on a pool thread: only decides whether to post a pump.
    void OnTimer()
    {
        bool startPump;
        lock (this)
        {
            if (IsFinishing) return;
            startPump = ScheduleLocked(Now);
        }

        if (startPump)
            Start();
    }

    // Post, never Dispatcher.InvokeAsync: InvokeAsync runs inline when the dispatcher is idle or when called on it.
    void Start() => _context.Post(Pump, this);

    // One item per posted turn, so Blazor's own work interleaves with our items.
    void RunOne()
    {
        var previous = SwapCurrent(this);
        try
        {
            object exe = null;
            bool finishing;
            lock (this)
            {
                finishing = IsFinishing;
                if (!finishing)
                    exe=Dequeue(Now, out _);
            }

            if (!finishing)
                RunObject(exe);
            else
                FinishShutdown(); // A shutdown was requested: finish it here, on the logical thread, after the item.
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
                    // If Shutdown() raced in after the check in try above, FinishShutdown()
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

    /// <inheritdoc/>
    protected override void InitiateShutdown()
    {
        if (!_timerDisposed)
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
        if (!_scheduled && !_shutdownDone)
        {
            _scheduled = true;
            Start();
        }
    }

    /// <inheritdoc/>
    protected override void FinishShutdown()
    {
        lock (this)
        {
            _shutdownDone = true;
            if (!_timerDisposed)
            {
                _timerDisposed = true;
                _timer.Dispose();
            }
        }

        base.FinishShutdown();
    }

    /// <summary>Called when the circuit's scope is disposed. May be called more than once.</summary>
    public void Dispose() => Shutdown();
}
