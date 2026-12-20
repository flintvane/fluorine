using System;
using System.Threading;
using System.Windows.Input;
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
/// at once; it never blocks. A reaction runs when the dispatcher reaches it, in order with the other queued work.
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
    readonly Dispatcher _dispatcher;
    readonly bool _ownsDispatcher;
    readonly TimedQueue _queue = new();
    readonly DispatcherTimer _timer;

    internal DispatcherScheduler(Dispatcher dispatcher, bool ownsDispatcher)
    {
        _dispatcher = dispatcher;
        _ownsDispatcher = ownsDispatcher;
        _timer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher);
        _timer.Tick += WakeUp;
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
            scheduler.CompleteShutdown();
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

    /// <summary>
    /// Queues <paramref name="action"/> to run on the dispatcher at normal priority, without blocking and without
    /// running it inline. The action does not run before <paramref name="ts"/> has passed.
    /// </summary>
    /// <remarks>The action is queued at once and waits on a <c>DispatcherTimer</c>, so nothing on the dispatcher
    /// is held while it waits. This scheduler honours timed scheduling: delayed triggers and suspensions of
    /// reactions take effect at the times given as well. Work that arrives after the shutdown began is dropped,
    /// and an action still waiting for its delay when the shutdown begins does not run. An exception from the
    /// action goes to <see cref="Reactive.UnhandledException"/>. See semantics-cs.md 5.4.</remarks>
    /// <param name="ts">How long the action waits. <see cref="TimeSpan.Zero"/> runs it in its turn.</param>
    /// <param name="action">The work to run on the dispatcher thread. Null does nothing.</param>
    public override void Queue(TimeSpan ts, Action action)
    {
        if (action == null) return;
        long when = Later(ts);
        lock (this)
        {
            if (IsFinishing) return;
            _queue.AddAction(action, when);
            QueueQueueRun();
        }
    }

    private bool queueRunQueued;

    private void QueueQueueRun()
    {
        if (queueRunQueued) return;
        queueRunQueued = true;
        _dispatcher.Queue(QueueRun);
    }


    private void QueueRun()
    {
        Reaction reaction;
        Action action;
        _timer.Stop();
        lock (this)
        {
            queueRunQueued = false;
            if (IsFinishing) return;
            var now = Now;
            if (!_queue.TryDequeueDue(now, out reaction, out action, out var nextDue))
            {
                ulong wait = ((ulong)nextDue) - (ulong)now;
                if (!_queue.IsEmpty)
                    WakeUpIn(wait);
                return;
            }
        }

        if (reaction != null)
            Run(reaction);
        else
            Reactive.SafeInvoke(action);
        lock (this)
            if (!_queue.IsEmpty)
                QueueQueueRun();
    }

    private void WakeUp(object sender, EventArgs e) 
        => QueueRun();

    private void WakeUpIn(ulong wait)
    {
        if (wait > 60000) wait = 60000;  // Every minute waking up just to check is not too wrong
        _timer.Interval = TimeSpan.FromMilliseconds(wait);
        _timer.Start();
    }

    internal override void ModifyQueuePos(Reaction reaction, TimingChange change)
    {
        lock (this)
        {
            if (IsFinishing) return;
            if (!_queue.ModifyQueuePos(reaction, change)) return;
            QueueQueueRun();
        }
    }

    /// <summary>
    /// Requests the shutdown of this scheduler and returns without waiting. The cleanup runs on the
    /// dispatcher thread once the item that is running has returned. A scheduler made by <c>CreateNew</c> then
    /// ends its dispatcher; one attached with <see cref="AttachToCurrent"/> leaves it running.
    /// See <see cref="Scheduler.Shutdown"/>.
    /// </summary>
    public override void Shutdown()
    {
        if (!RequestShutdown()) return;

        if (_ownsDispatcher)
        {
            // Invoke shutdown on the own thread will hang as the thread cannot finish
            _dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
        }
        else
        {
            // If the dispatcher is on another thread and we don't own the dispatcher then 
            // we can only request the scheduler shutdown on the other one and do nothing else
            _dispatcher.Queue(CompleteShutdown, DispatcherPriority.Send);
        }
    }
    
    /// <inheritdoc/>
    protected override void CompleteShutdown()
    {
        lock (this)
        {
            _queue.Clear();
            queueRunQueued = false;
        }
        _timer.Stop();
        base.CompleteShutdown();
    }
}