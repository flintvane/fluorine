using System;
using System.Threading;
using System.Windows.Forms;
using WinFormsTimer = System.Windows.Forms.Timer;

namespace Fluorine;

/// <summary>
/// The scheduler for the WinForms message loop of a thread. Reactions that update controls run on the UI
/// thread, so they can assign control properties directly.
/// </summary>
/// <remarks>
/// <para>Get one with <see cref="AttachToCurrent"/> for the application's UI thread, or with
/// <see cref="CreateNew(string)"/> for a separate thread that runs its own message loop. It lives in
/// <c>Fluorine.WinForms</c>; the namespace is <c>Fluorine</c>. A thread has at most one scheduler, of any type,
/// and it stays the same object for as long as the thread lives. <see cref="Reactor()"/> and
/// <c>FormsReactor</c> pick it up through <see cref="Scheduler.Current"/> when created on that thread.</para>
/// <para><see cref="Scheduler.Queue(Action)"/> posts the work to the WinForms synchronisation context and
/// returns at once; it never blocks. Delayed work waits on a WinForms timer, which does not hold the
/// message loop. Work that throws is logged through
/// <see cref="Reactive.UnhandledException"/> and the loop keeps going.</para>
/// <para>After the shutdown has finished, a scheduler made by <see cref="CreateNew(string)"/> ends the message loop it
/// created, and one attached with <see cref="AttachToCurrent"/> leaves the application's loop running.
/// <see cref="Scheduler.Current"/> is null on that thread afterwards, and work offered later is dropped.
/// See semantics-cs.md 3.7, 3.8 and 6.1–6.3.</para>
/// </remarks>
/// <example>
/// <code>
/// public class MainForm : Form
/// {
///     protected override void OnLoad(EventArgs e)
///     {
///         base.OnLoad(e);
///         WinFormsScheduler.AttachToCurrent();   // the message loop is running here
///         var forms = new FormsReactor();
///         // bind controls with forms.BindText, BindVisible, BindEnabled
///     }
/// }
/// </code>
/// </example>
public sealed class WinFormsScheduler : Scheduler
{
    private SynchronizationContext syncContext;

    readonly WinFormsTimer _timer;
    bool _timerDisposed;

    WinFormsScheduler(SynchronizationContext syncContext)
    {
        this.syncContext = syncContext;
        _timer = CreateTimer();
    }

    // Private method to set up a WinForms synchronisation context
    private ApplicationContext appContext;

    private WinFormsScheduler()
    {
        appContext = new ApplicationContext();
        _timer = CreateTimer();
    }

    // A WinForms timer belongs to the thread that creates it, so it is made here, on the UI thread.
    private WinFormsTimer CreateTimer()
    {
        var timer = new WinFormsTimer();
        timer.Tick += WakeUp;
        return timer;
    }

    /// <summary>
    /// Attaches a scheduler to the WinForms synchronisation context of the calling thread. Call it on the UI thread
    /// once the message loop has started, for example in <c>OnLoad</c>.
    /// </summary>
    /// <remarks>
    /// <para>The WinForms context is installed when the message loop starts, not when a form or control is
    /// constructed. <c>Application.Run(new Form())</c> constructs the form first, so attaching in the form
    /// constructor finds no context and throws.</para>
    /// <para>Calling it again on the same thread returns the scheduler that is already attached. The scheduler uses
    /// the loop that is already running, so the shutdown leaves that loop running (semantics-cs.md 3.7).
    /// See semantics-cs.md 6.1 and 6.2.</para>
    /// </remarks>
    /// <returns>The scheduler of the calling thread.</returns>
    /// <exception cref="ReactiveException">The calling thread already has a scheduler of another type, or it has no
    /// <c>WindowsFormsSynchronizationContext</c>.</exception>
    /// <example>
    /// <code>
    /// protected override void OnLoad(EventArgs e)
    /// {
    ///     base.OnLoad(e);
    ///     var scheduler = WinFormsScheduler.AttachToCurrent();
    ///     var forms = new FormsReactor(scheduler);
    /// }
    /// </code>
    /// </example>
    public static WinFormsScheduler AttachToCurrent()
    {
        if (Current is WinFormsScheduler existing)
            return existing;
        if (Current != null)
            throw new ReactiveException("This thread already has a scheduler of another type.");

        var context = SynchronizationContext.Current as WindowsFormsSynchronizationContext;
        if (context == null)
            throw new ReactiveException("WinFormsScheduler requires a WindowsFormsSynchronizationContext on the calling thread.");
        return new WinFormsScheduler(context);
    }

    /// <inheritdoc />
    protected override void OnQueueModified() => QueueQueueRun();

    private bool queueRunQueued;

    private void QueueQueueRun()
    {
        if (queueRunQueued) return;
        queueRunQueued = true;
        syncContext.Post(_ => QueueRun(), null);
    }

    // Runs on the UI thread, one item per posted message.
    private void QueueRun()
    {
        Reaction reaction;
        Action action;
        if (IsFinished) return; // a message posted before the shutdown finished; the timer is disposed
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
        {
            if (!IsFinishing && !_queue.IsEmpty)
                QueueQueueRun();
        }
    }

    private void WakeUp(object sender, EventArgs e)
        => QueueRun();

    private void WakeUpIn(ulong wait)
    {
        if (wait > 60000) wait = 60000; // Every minute waking up just to check is not too wrong
        if (wait < 1) wait = 1; // A WinForms timer refuses an interval below 1 ms
        _timer.Interval = (int)wait;
        _timer.Start();
    }

    /// <summary>
    /// Requests the shutdown of this scheduler and returns without waiting. The cleanup runs on the UI thread
    /// once the item that is running has returned. A scheduler made by <c>CreateNew</c> then ends its message
    /// loop; one attached with <see cref="AttachToCurrent"/> leaves the application's loop running.
    /// See <see cref="Scheduler.Shutdown"/>.
    /// </summary>
    public override void Shutdown()
    {
        if (!RequestShutdown()) return;
        syncContext.Post(d => CompleteShutdown(), null);
    }

    /// <summary>
    /// Finishes the shutdown as <see cref="Scheduler.CompleteShutdown"/> does, and ends the message loop first
    /// when this scheduler created it.
    /// </summary>
    protected override void CompleteShutdown()
    {
        lock (this)
        {
            _queue.Clear();
            queueRunQueued = false;
        }

        if (!_timerDisposed)
        {
            _timerDisposed = true;
            _timer.Stop();
            _timer.Tick -= WakeUp;
            _timer.Dispose();
        }

        if (IsCurrentScheduler)
            appContext?.ExitThread();
        base.CompleteShutdown();
    }

    /// <summary>
    /// Starts a new thread named <paramref name="name"/> with a WinForms message loop running on it, and a scheduler
    /// for that loop. It behaves as <c>ThreadScheduler.CreateNew</c>, with a message loop in place of the event loop.
    /// </summary>
    /// <remarks>
    /// <para>The thread is a single-threaded apartment thread, as WinForms requires.
    /// The method returns once the scheduler is installed on the new thread, and the loop keeps running. When
    /// the thread or its scheduler cannot be brought up, the platform exception reaches the caller unchanged
    /// and unlogged, and no scheduler remains for that thread.</para>
    /// </remarks>
    /// <param name="name">The thread name, shown in logs and debuggers. It must not be null or empty.</param>
    /// <returns>The running scheduler.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null or empty. No thread is created.</exception>
    /// <example>
    /// <code>
    /// var scheduler = WinFormsScheduler.CreateNew("tool-window");
    /// scheduler.Run(() =>
    /// {
    ///     var form = new Form { Text = "Tools" };   // made on the new message-loop thread
    ///     var forms = new FormsReactor();
    ///     forms.BindText(form, () => "Count: " + count.Value);
    ///     form.Show();
    /// });
    /// // later, from any thread:
    /// scheduler.Shutdown();   // ends the message loop that CreateNew started
    /// </code>
    /// </example>
    public static WinFormsScheduler CreateNew(string name)
    {
        ValidateSchedulerName(name);

        Exception error = null;
        WinFormsScheduler created = null;
        var ready = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            WinFormsScheduler scheduler = null;
            try
            {
                try
                {
                    scheduler = new WinFormsScheduler();
                    var dispatcher = new Control();
                    _ = dispatcher.Handle;
                    scheduler.syncContext = SynchronizationContext.Current;
                    dispatcher.BeginInvoke(() =>
                    {
                        ready.Set();
                        dispatcher.Dispose();
                    });
                    created = scheduler;
                }
                catch (Exception ex)
                {
                    error = ex;
                    try
                    {
                        scheduler?.CompleteShutdown();
                    }
                    catch (Exception nested)
                    {
                        error = new AggregateException(ex, nested);
                    }

                    ready.Set();
                    return;
                }

                try
                {
                    Application.Run(scheduler.appContext);
                }
                catch (Exception ex)
                {
                    Reactive.OnUnhandledException(ex);
                    try
                    {
                        if (!scheduler.IsFinished)
                            scheduler.CompleteShutdown();
                    }
                    catch (Exception e2)
                    {
                        Reactive.OnUnhandledException(e2);
                    }

                    if (!ready.IsSet)
                    {
                        error = ex;
                        ready.Set();
                    }
                }
            }
            catch (Exception ex)
            {
                error = ex;
                ready.Set();
            }
        });
        thread.IsBackground = true;
        thread.Name = name;
        // Only the Windows UI schedulers ask for an apartment (STA); other threads keep the default.
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        return error != null ? throw error : created;
    }

    /// <summary>
    /// Starts a new message-loop thread as <see cref="CreateNew(string)"/> does, then runs <paramref name="a"/> on
    /// it with <see cref="Scheduler.Run(System.Action)"/> and returns when it has finished.
    /// </summary>
    /// <remarks>
    /// If the action throws, the exception reaches the caller of <c>CreateNew</c> and is not logged; the new
    /// scheduler keeps running. See semantics-cs.md 6.1.
    /// </remarks>
    /// <param name="name">The thread name, shown in logs and debuggers. It must not be null or empty.</param>
    /// <param name="a">The action to run on the new thread, for example to create a form.</param>
    /// <returns>The running scheduler.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null or empty. No thread is created.</exception>
    public static WinFormsScheduler CreateNew(string name, Action a)
    {
        var r = CreateNew(name);
        r.Run(a);
        return r;
    }
}