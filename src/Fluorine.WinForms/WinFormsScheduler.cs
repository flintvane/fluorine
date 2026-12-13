using System;
using System.Threading;
using System.Windows.Forms;

namespace Fluorine
{
    /// <summary>
    /// The scheduler for the WinForms message loop of a thread. Reactions that update controls run on the UI
    /// thread, so they can assign control properties directly.
    /// </summary>
    /// <remarks>
    /// <para>Get one with <see cref="AttachToCurrent"/> for the application's UI thread, or with
    /// <see cref="CreateNew"/> for a separate thread that runs its own message loop. It lives in
    /// <c>Fluorine.WinForms</c>; the namespace is <c>Fluorine</c>. A thread has at most one scheduler, of any type,
    /// and it stays the same object for as long as the thread lives. <see cref="Reactor()"/> and
    /// <c>FormsReactor</c> pick it up through <see cref="Scheduler.Current"/> when created on that thread.</para>
    /// <para><see cref="Scheduler.Queue(Action)"/> posts the work to the WinForms synchronisation context and
    /// returns at once; it never blocks. Work that throws is logged through
    /// <see cref="Reactive.UnhandledException"/> and the loop keeps going.</para>
    /// <para>After the shutdown has finished, a scheduler made by <see cref="CreateNew"/> ends the message loop it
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
        [ThreadStatic] static int t_executing;

        private SynchronizationContext _context;

        WinFormsScheduler(SynchronizationContext context)
        {
            _context = context;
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

        /// <summary>
        /// How many work items this scheduler is running on the calling thread right now.
        /// </summary>
        /// <remarks>It counts nested runs, which occur when a shutdown pumps messages from inside a work item.</remarks>
        protected override int ExecutingWorkDepth => t_executing;

        /// <summary>
        /// Posts <paramref name="action"/> to the WinForms synchronisation context, without blocking and without running it inline.
        /// </summary>
        /// <remarks>Work that arrives after the shutdown began is dropped. An exception from the action goes to
        /// <see cref="Reactive.UnhandledException"/>. See semantics-cs.md 6.3.</remarks>
        /// <param name="action">The work to run on the UI thread. Null does nothing.</param>
        public override void Queue(Action action)
        {
            if (action == null) return;
            lock (this)
                if (HasStartedShutdown)
                    return;
            _context.Post(_ => Reactive.SafeInvoke(action), null);
        }

        public override void Shutdown()
        {
            lock (this)
            {
                if (_state >= StateShuttingDown) return;
                _state = StateShuttingDown;
            }

            if (IsOwnerThread)
                CompleteShutdown();
            else
            {
                _context.Post(d => CompleteShutdown(), null); // This is a problem.... Why would we wait until it finished?
                WaitUntilFinished();
            }
        }

        protected override void CompleteShutdown()
        {
            if (IsOwnerThread)
                ctx?.ExitThread();
            base.CompleteShutdown();
        }

        // Private method to set up a WinForms synchronisation context
        private ApplicationContext ctx;
        private WinFormsScheduler() : base(true)
        {
            ctx = new ApplicationContext();
        }

        /// <summary>
        /// Starts a new thread named <paramref name="name"/> with a WinForms message loop running on it, and a scheduler
        /// for that loop. It behaves as <c>DispatcherScheduler.CreateNew</c>, with a message loop in place of the dispatcher.
        /// </summary>
        /// <remarks>
        /// <para>The thread is a single-threaded apartment thread, as WinForms requires. <paramref name="initial"/> is the
        /// first message the new scheduler runs; nothing runs before it, including work from
        /// <see cref="Reactive.Shutdown"/>. The method returns once that message has finished, and the loop keeps
        /// running. If the action throws, the exception goes to <see cref="Reactive.UnhandledException"/> and the
        /// scheduler is still returned. When the thread or its scheduler cannot be brought up, the platform
        /// exception reaches the caller unchanged and unlogged, and no scheduler remains for that thread.</para>
        /// <para>Create forms and reactors for this thread inside <paramref name="initial"/> or in work queued afterwards,
        /// because controls have to be made on the thread that runs their loop. When the shutdown has finished, the
        /// scheduler ends the message loop it created (semantics-cs.md 3.7). See semantics-cs.md 5.2 and 6.1.</para>
        /// </remarks>
        /// <param name="name">The thread name, shown in logs and debuggers. It must not be null or empty.</param>
        /// <param name="initial">Optional first action, run on the new thread with <see cref="Scheduler.Current"/> already set.</param>
        /// <returns>The running scheduler.</returns>
        /// <exception cref="ReactiveException"><paramref name="name"/> is null or empty. No thread is created.</exception>
        /// <example>
        /// <code>
        /// var scheduler = WinFormsScheduler.CreateNew("tool-window", () =>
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
                        scheduler.BindWithoutPublishing();
                        var dispatcher = new Control();
                        _ = dispatcher.Handle;
                        scheduler._context = SynchronizationContext.Current;
                        dispatcher.BeginInvoke(() =>
                        {
                            ready.Set();
                            dispatcher.Dispose();
                        });
                        scheduler.Publish();
                        created = scheduler;
                    }
                    catch (Exception ex)
                    {
                        error = ex;
                        try
                        {
                            WinFormsScheduler tempQualifier = scheduler;
                            if (tempQualifier != null)
                            {
                                tempQualifier.CompleteShutdown();
                            }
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
                       Application.Run(scheduler.ctx);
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

        public static WinFormsScheduler CreateNew(string name, Action a)
        {
            var r = CreateNew(name);
            r.Run(a);
            return r;
        }
    }
}