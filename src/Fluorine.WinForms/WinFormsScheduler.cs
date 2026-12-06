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
        int _pending;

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

            ClaimCurrentThread(typeof(WinFormsScheduler));
            try
            {
                var context = SynchronizationContext.Current as WindowsFormsSynchronizationContext;
                if (context == null)
                    throw new ReactiveException("WinFormsScheduler requires a WindowsFormsSynchronizationContext on the calling thread.");
                return new WinFormsScheduler(context);
            }
            finally
            {
                ReleaseClaim();
            }
        }

        /// <summary>
        /// How many work items this scheduler is running on the calling thread right now.
        /// </summary>
        /// <remarks>It counts nested runs, which occur when a shutdown pumps messages from inside a work item.</remarks>
        protected override int ExecutingWorkDepth => t_executing;

        /// <summary>
        /// How many work items have been posted to the message loop and have not finished yet.
        /// </summary>
        protected override int PendingWork => _pending;

        /// <summary>
        /// Posts <paramref name="action"/> to the WinForms synchronisation context, without blocking and without running it inline.
        /// </summary>
        /// <remarks>Work that arrives after the shutdown began is dropped. An exception from the action goes to
        /// <see cref="Reactive.UnhandledException"/>. See semantics-cs.md 6.3.</remarks>
        /// <param name="action">The work to run on the UI thread. Null does nothing.</param>
        protected override void Schedule(Action action)
        {
            if (action == null)
                return;
            lock (this)
            {
                if (HasStartedShutdown)
                    return;
                _pending++;
            }

            try
            {
                _context.Post(_ => InvokeWork(action), null);
            }
            catch
            {
                NoteWorkFinished();
                throw;
            }
        }

        /// <summary>
        /// Wakes the message loop so the shutdown can finish once the queued work is done.
        /// </summary>
        /// <remarks>When nothing is pending and the caller is another thread, it posts the message that completes the
        /// shutdown to the UI thread.</remarks>
        protected override void OnShutdownRequested()
        {
            var postSentinel = false;
            lock (this)
            {
                if (_pending == 0 && !IsOwnerThread)
                    postSentinel = true;
            }

            if (!postSentinel)
                return;
            try
            {
                _context.Post(_ => CompleteShutdown(), null);
            }
            catch
            {
                CompleteShutdown();
                throw;
            }
        }

        /// <summary>
        /// Runs the queued work on the UI thread when <see cref="Scheduler.Shutdown"/> is called there.
        /// </summary>
        /// <remarks>It processes window messages with <c>Application.DoEvents</c> until nothing but the current work item
        /// is pending, so the call returns after the work that was queued before the shutdown has run.</remarks>
        protected override void DrainOnOwnerThread()
        {
            while (true)
            {
                int pending;
                lock (this)
                    pending = _pending;
                if (pending <= t_executing)
                    return;
                Application.DoEvents();
            }
        }

        /// <summary>
        /// Ends the message loop when this scheduler created it, and leaves it running when the scheduler attached to it.
        /// </summary>
        /// <remarks>See semantics-cs.md 3.7.</remarks>
        protected override void OnShutdownFinished()
        {
            if (IsOwnerThread)
                ctx?.ExitThread();
        }

        void InvokeWork(Action action)
        {
            t_executing++;
            try
            {
                action?.Invoke();
            }
            catch (Exception ex)
            {
                Reactive.OnUnhandledException(ex);
            }
            finally
            {
                t_executing--;
                NoteWorkFinished();
            }
        }

        void NoteWorkFinished()
        {
            var complete = false;
            lock (this)
            {
                if (_pending > 0)
                    _pending--;
                if (HasStartedShutdown && !IsFinished && _pending <= 0 && t_executing == 0)
                    complete = true;
            }

            if (complete)
                CompleteShutdown();
        }

        // Private method to set up a WinForms synchronisation context
        private ApplicationContext ctx;
        private WinFormsScheduler(): base(true)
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
        public static WinFormsScheduler CreateNew(string name, Action initial=null)
        {
            return StartOwnedThread(name,
                ApartmentState.STA,
                typeof(WinFormsScheduler),
                () =>
                {
                   
                    return new WinFormsScheduler();
                },
                (s, a) =>
                {
                    var dispatcher = new Control();
                    _ = dispatcher.Handle;
                    s._context = SynchronizationContext.Current;
                    dispatcher.BeginInvoke(()=>
                    {
                        a?.Invoke();
                        dispatcher.Dispose();
                    });
                },
                (s) =>
                {
                    Application.Run(s.ctx);
                },
                initial);
        }
    }
}