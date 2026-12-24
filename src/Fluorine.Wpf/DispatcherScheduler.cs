using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows.Threading;

namespace Fluorine;

/// <summary>
/// The scheduler for a WPF <c>Dispatcher</c>. Reactions that update the UI run on the dispatcher thread, so they
/// can touch controls and bound properties directly.
/// </summary>
/// <remarks>
/// <para>Get one with <see cref="AttachToCurrent"/> for the application's own UI thread, or with
/// <see cref="CreateNew(string, ApartmentState?)"/> for a separate dispatcher thread. It lives in <c>Fluorine.Wpf</c>; the namespace is
/// <c>Fluorine</c>. A thread has at most one scheduler, of any type, and it stays the same object for as long as the
/// thread lives. <see cref="Reactor()"/> picks it up through <see cref="Scheduler.Current"/> when created on that
/// thread.</para>
/// <para><see cref="Scheduler.Queue(Action)"/> hands the work to the dispatcher at normal priority and returns
/// at once; it never blocks. One dispatcher turn runs the due items that fit in a few milliseconds, then yields
/// so input and rendering stay responsive. A reaction runs when the dispatcher reaches it, in order with the
/// other queued work.
/// Work that throws is logged through <see cref="Reactive.UnhandledException"/> and the dispatcher keeps going.</para>
/// <para>After <see cref="Scheduler.Shutdown"/> or <see cref="Reactive.Shutdown"/> has finished, a scheduler
/// made by <see cref="CreateNew(string, ApartmentState?)"/> ends the dispatcher thread it created, and one attached with
/// <see cref="AttachToCurrent"/> leaves the application's dispatcher running, so the application ends it as usual.
/// <see cref="Scheduler.Current"/> is null on that thread afterwards, and work offered later is dropped.
/// Work that is still queued when the shutdown is requested does not run.
/// See semantics-cs.md 3.7, 3.8 and 5.1–5.4.</para>
/// </remarks>
/// <example>
/// <code>
/// public partial class App : Application
/// {
///     protected override void OnStartup(StartupEventArgs e)
///     {
///         base.OnStartup(e);
///         DispatcherScheduler.AttachToCurrent();   // the UI thread now has a scheduler
///     }
///
///     protected override void OnExit(ExitEventArgs e)
///     {
///         Reactive.Shutdown();                     // drain the work, dispose the reactors
///         base.OnExit(e);
///     }
/// }
/// </code>
/// </example>
public sealed class DispatcherScheduler : Scheduler
{
    // A few milliseconds of due work, then the dispatcher turn ends so input and rendering can run.
    // Stopwatch, not Now: TickCount64 often moves in ~15 ms steps, which is coarser than this budget.
    const long SliceMs = 3;
    static readonly long SliceTicks = Math.Max(1, Stopwatch.Frequency * SliceMs / 1000);

    // One delegate for every posted turn. BeginInvoke still allocates the operation; this avoids a closure on top.
    static readonly Action<object> PostedRun = RunPosted;

    readonly Dispatcher _dispatcher;
    readonly bool _ownsDispatcher;
    readonly DispatcherTimer _timer;

    // Dispatcher thread only. True from Start until Stop. QueueRun, the tick and FinishShutdown all run there.
    bool _timerRunning;

    // "A QueueRun operation is waiting in the dispatcher queue." Guarded by lock (this).
    bool _queueRunQueued;

    // QueueRun frames on this thread. Guarded by lock (this). While > 0, the drain sees new items itself.
    int _queueRunDepth;

    // RunObject frames on this thread. Volatile so the dispatcher hook can skip the lock when it is zero.
    volatile int _insideRunObject;

    // A nested dispatcher pump has posted or started work while an item is running. Guarded by lock (this).
    bool _nestedPump;

    // An item queued further work and no pump has asked for it yet. The drain runs it after the item returns.
    // Guarded by lock (this).
    bool _deferredPump;

    bool _hooked;

    internal DispatcherScheduler(Dispatcher dispatcher, bool ownsDispatcher)
    {
        _dispatcher = dispatcher;
        _ownsDispatcher = ownsDispatcher;
        _timer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher);
        _timer.Tick += WakeUp;
        // Constructor runs on the dispatcher thread (CreateNew posts it, AttachToCurrent is called there).
        _dispatcher.Hooks.OperationPosted += OnOperationPosted;
        _hooked = true;
    }

    /// <summary>
    /// Starts a new thread named <paramref name="name"/> with a WPF dispatcher running on it, and a
    /// scheduler for that dispatcher. Use it for a second UI thread, or for a dispatcher that is
    /// independent of the application's main one.
    /// </summary>
    /// <param name="name">The thread name, shown in logs and debuggers. It must not be null or empty.</param>
    /// <param name="sta">Pass <see cref="ApartmentState.STA"/> to make the thread a single-threaded apartment
    /// thread, which windows need. The default is not to set an apartment.</param>
    /// <returns>The running scheduler.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null or empty. No thread is created.</exception>
    /// <example>
    /// <code>
    /// var scheduler = DispatcherScheduler.CreateNew("tool-window", ApartmentState.STA);
    /// var window = scheduler.Run(() =>
    /// {
    ///     var w = new Window { Title = "Tools" };   // made on the new dispatcher thread
    ///     new Reactor().Add(() => w.Title = "Count: " + count.Value);
    ///     w.Show();
    ///     return w;
    /// });
    /// // later, from any thread:
    /// scheduler.Shutdown();   // ends the dispatcher thread that CreateNew started
    /// </code>
    /// </example>
    public static DispatcherScheduler CreateNew(string name, ApartmentState? sta = null)
    {
        ValidateSchedulerName(name);
        var ready = new ManualResetEventSlim(false);
        DispatcherScheduler scheduler = null;
        var thread = new Thread(() => Reactive.SafeInvoke(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.Queue(() =>
            {
                scheduler = new DispatcherScheduler(Dispatcher.CurrentDispatcher, true);
                ready.Set();
            });
            Reactive.SafeInvoke(Dispatcher.Run);
            scheduler.FinishShutdown();
        }));
        if (sta.HasValue)
            thread.SetApartmentState(sta.Value);
        thread.Name = name;
        thread.Start();
        ready.Wait();
        return scheduler;
    }

    /// <summary>
    /// Starts a new dispatcher thread as <see cref="CreateNew(string, ApartmentState?)"/> does, then runs
    /// <paramref name="action"/> on it with <see cref="Scheduler.Run(System.Action)"/> and returns when it has finished.
    /// </summary>
    /// <remarks>
    /// The thread is not set to a single-threaded apartment; to create windows in the action, use
    /// <c>CreateNew(name, ApartmentState.STA)</c> and <see cref="Scheduler.Run(System.Action)"/> instead.
    /// If the action throws, the exception reaches the caller of <c>CreateNew</c> and is not logged; the
    /// new scheduler keeps running. See semantics-cs.md 5.2.
    /// </remarks>
    /// <param name="name">The thread name, shown in logs and debuggers. It must not be null or empty.</param>
    /// <param name="action">The action to run on the new thread.</param>
    /// <returns>The running scheduler.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null or empty. No thread is created.</exception>
    public static DispatcherScheduler CreateNew(string name, Action action)
    {
        var r = CreateNew(name);
        r.Run(action);
        return r;
    }

    /// <summary>
    /// Attaches a scheduler to the WPF dispatcher of the calling thread. Call it on the UI thread, for example
    /// in <c>OnStartup</c>, before creating reactors there.
    /// </summary>
    /// <remarks>
    /// Calling it again on the same thread returns the scheduler that is already attached. The scheduler uses the
    /// dispatcher that is already running, so the shutdown leaves that dispatcher running
    /// (semantics-cs.md 3.7). See semantics-cs.md 5.3.
    /// </remarks>
    /// <returns>The scheduler of the calling thread.</returns>
    /// <exception cref="ReactiveException">The calling thread already has a scheduler of another type.</exception>
    /// <example>
    /// <code>
    /// var scheduler = DispatcherScheduler.AttachToCurrent();
    /// var again = DispatcherScheduler.AttachToCurrent();   // the same object
    /// var reactor = new Reactor();                         // uses scheduler
    /// </code>
    /// </example>
    public static DispatcherScheduler AttachToCurrent()
    {
        if (Current is DispatcherScheduler existing)
            return existing;
        if (Current != null)
            throw new ReactiveException("This thread already has a scheduler of another type.");
        return new DispatcherScheduler(Dispatcher.CurrentDispatcher, false);
    }

    /// <inheritdoc />
    protected override void OnQueueModified()
    {
        // Called under lock (this), on whichever thread queued the item.
        if (_insideRunObject > 0)
        {
            // The running item might be inside a nested pump (a modal dialog, DoEvents, PushFrame).
            // That pump only sees work that has been posted. A plain chain has no pump: the drain
            // runs the new item when this one returns, and posting now would allocate a turn per link.
            if (_nestedPump)
                QueueQueueRun();
            else
                _deferredPump = true;
            return;
        }

        if (_queueRunDepth > 0)
            return;

        QueueQueueRun();
    }

    // Raised on the thread that posted, outside the dispatcher's own lock.
    void OnOperationPosted(object sender, DispatcherHookEventArgs e)
    {
        if (_insideRunObject == 0)
            return;

        lock (this)
        {
            if (_insideRunObject == 0)
                return;
            _nestedPump = true;
            if (!_deferredPump)
                return;
            _deferredPump = false;
            QueueQueueRun();
        }
    }

    // Caller holds lock (this).
    void QueueQueueRun()
    {
        if (_queueRunQueued || IsFinishing)
            return;
        _queueRunQueued = true;
        _dispatcher.BeginInvoke(DispatcherPriority.Normal, PostedRun, this);
    }

    static void RunPosted(object state) => Reactive.SafeInvoke(((DispatcherScheduler)state).QueueRun);

    void QueueRun()
    {
        StopTimer();
        long sliceEnd = Stopwatch.GetTimestamp() + SliceTicks;
        lock (this)
        {
            // This turn is running now. A later post has to set the flag again.
            _queueRunQueued = false;
            _queueRunDepth++;
        }

        try
        {
            while (RunOne())
            {
                if (unchecked(Stopwatch.GetTimestamp() - sliceEnd) >= 0)
                    break;
            }
        }
        finally
        {
            // RunObject swallows action and reaction failures. The re-entrancy check in Reaction.Run
            // still throws; schedule whatever is left so that throw does not strand the queue.
            lock (this)
            {
                _queueRunDepth--;
                if (!IsFinishing)
                    ScheduleAfterDrain();
            }
        }
    }

    // One item per call, in its own frame. While the drain waits, or moves on to the next item, no stack
    // slot still refers to the previous one, so a finished run does not keep its reaction and that
    // reaction's reactor reachable (semantics.md 12.13). A local in QueueRun itself can stay reported
    // live by the JIT, in Debug builds, even after it is set to null.
    [MethodImpl(MethodImplOptions.NoInlining)]
    bool RunOne()
    {
        object exe;
        lock (this)
        {
            if (IsFinishing)
                return false;
            exe = Dequeue(Now, out _);
            if (exe == null)
                return false;
            _insideRunObject++;
        }

        try
        {
            RunObject(exe);
            return true;
        }
        finally
        {
            lock (this)
            {
                _insideRunObject--;
                if (_insideRunObject == 0)
                {
                    _nestedPump = false;
                    _deferredPump = false;
                }
            }
        }
    }

    // Caller holds lock (this). Runs on the dispatcher thread.
    void ScheduleAfterDrain()
    {
        if (IsFinishing || _queueRunQueued)
            return;
        if (!HasQueued(out long due))
            return;

        long now = Now;
        if (due <= now)
        {
            QueueQueueRun();
            return;
        }

        ulong wait = unchecked((ulong)due - (ulong)now);
        WakeUpIn(wait);
    }

    void WakeUp(object sender, EventArgs e)
    {
        // The tick has fired. DispatcherTimer keeps going until Stop.
        StopTimer();
        QueueRun();
    }

    void WakeUpIn(ulong wait)
    {
        if (wait > 60000)
            wait = 60000; // Every minute waking up just to check is not too wrong
        var interval = TimeSpan.FromMilliseconds(wait);
        if (_timerRunning && _timer.Interval == interval)
            return;
        if (_timerRunning)
            StopTimer();
        _timer.Interval = interval;
        _timer.Start();
        _timerRunning = true;
    }

    void StopTimer()
    {
        if (!_timerRunning)
            return;
        _timerRunning = false;
        _timer.Stop();
    }

    /// <inheritdoc/>
    protected override void InitiateShutdown()
    {
        if (_ownsDispatcher)
            // Invoke shutdown on the own thread will hang as the thread cannot finish
            _dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
        else
            // If the dispatcher is on another thread and we don't own the dispatcher then
            // we can only request the scheduler shutdown on the other one and do nothing else
            _dispatcher.Queue(FinishShutdown, DispatcherPriority.Send);
    }

    /// <inheritdoc/>
    protected override void FinishShutdown()
    {
        lock (this)
            _queueRunQueued = false;

        // One stop on the way out, even when the flag is already clear: a tick must not land after this.
        _timerRunning = false;
        _timer.Stop();
        Unhook();
        base.FinishShutdown();
    }

    void Unhook()
    {
        if (!_hooked)
            return;
        _hooked = false;
        // CreateNew calls FinishShutdown after Dispatcher.Run has returned.
        if (_dispatcher.HasShutdownStarted)
            return;
        _dispatcher.Hooks.OperationPosted -= OnOperationPosted;
    }
}