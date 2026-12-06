using System;
using System.Threading;
using System.Windows.Threading;

namespace Fluorine
{
    /// <summary>
    /// The scheduler for a WPF <c>Dispatcher</c>. Reactions that update the UI run on the dispatcher thread, so they
    /// can touch controls and bound properties directly.
    /// </summary>
    /// <remarks>
    /// <para>Get one with <see cref="AttachToCurrent"/> for the application's own UI thread, or with
    /// <see cref="CreateNew"/> for a separate dispatcher thread. It lives in <c>Fluorine.Wpf</c>; the namespace is
    /// <c>Fluorine</c>. A thread has at most one scheduler, of any type, and it stays the same object for as long as the
    /// thread lives. <see cref="Reactor()"/> picks it up through <see cref="Scheduler.Current"/> when created on that
    /// thread.</para>
    /// <para><see cref="Scheduler.Queue(Action)"/> hands the work to the dispatcher at normal priority and returns
    /// at once; it never blocks. A reaction runs when the dispatcher reaches it, in order with the other queued work.
    /// Work that throws is logged through <see cref="Reactive.UnhandledException"/> and the dispatcher keeps going.</para>
    /// <para>After <see cref="Scheduler.Shutdown"/> or <see cref="Reactive.Shutdown"/> has finished, a scheduler
    /// made by <see cref="CreateNew"/> ends the dispatcher thread it created, and one attached with
    /// <see cref="AttachToCurrent"/> leaves the application's dispatcher running, so the application ends it as usual.
    /// <see cref="Scheduler.Current"/> is null on that thread afterwards, and work offered later is dropped.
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
        [ThreadStatic] static int _tExecuting;

        readonly Dispatcher _dispatcher;
        readonly bool _ownsDispatcher;
        int _pending;
        DispatcherFrame _drainFrame;

        internal DispatcherScheduler(Dispatcher dispatcher, bool ownsDispatcher, bool announceImmediately)
            : base(announceImmediately)
        {
            _dispatcher = dispatcher;
            _ownsDispatcher = ownsDispatcher;
        }

        /// <summary>
        /// Starts a new thread named <paramref name="name"/> with a WPF dispatcher running on it, and a
        /// scheduler for that dispatcher. Use it for a second UI thread, or for a dispatcher that is
        /// independent of the application's main one.
        /// </summary>
        /// <remarks>
        /// <para>The thread is a single-threaded apartment thread, as WPF requires. <paramref name="initial"/> is the
        /// first message the new scheduler runs; nothing runs before it, including work from
        /// <see cref="Reactive.Shutdown"/>. The method returns once that message has finished, and the dispatcher keeps
        /// running. If the action throws, the exception goes to <see cref="Reactive.UnhandledException"/> and the
        /// scheduler is still returned. When the thread or its scheduler cannot be brought up, the platform
        /// exception reaches the caller unchanged and unlogged, and no scheduler remains for that thread.</para>
        /// <para>Create windows and reactors for this thread inside <paramref name="initial"/> or in work queued afterwards,
        /// because they have to be made on the dispatcher thread. When the shutdown has finished, the scheduler ends the
        /// dispatcher it created (semantics-cs.md 3.7). See semantics-cs.md 5.2.</para>
        /// </remarks>
        /// <param name="name">The thread name, shown in logs and debuggers. It must not be null or empty.</param>
        /// <param name="initial">Optional first action, run on the new thread with <see cref="Scheduler.Current"/> already set.</param>
        /// <returns>The running scheduler.</returns>
        /// <exception cref="ReactiveException"><paramref name="name"/> is null or empty. No thread is created.</exception>
        /// <example>
        /// <code>
        /// Window window = null;
        /// var scheduler = DispatcherScheduler.CreateNew("tool-window", () =>
        /// {
        ///     window = new Window { Title = "Tools" };   // made on the new dispatcher thread
        ///     new Reactor().Add(() => window.Title = "Count: " + count.Value);
        ///     window.Show();
        /// });
        /// // later, from any thread:
        /// scheduler.Shutdown();   // ends the dispatcher thread that CreateNew started
        /// </code>
        /// </example>
        public static DispatcherScheduler CreateNew(string name, Action initial = null)
        {
            return StartOwnedThread(
                name,
                ApartmentState.STA,
                typeof(DispatcherScheduler),
                () => new DispatcherScheduler(Dispatcher.CurrentDispatcher, true, false),
                (scheduler, action) => scheduler.EnqueueStartup(action),
                _ => Dispatcher.Run(),
                initial);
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

            ClaimCurrentThread(typeof(DispatcherScheduler));
            try
            {
                return new DispatcherScheduler(Dispatcher.CurrentDispatcher, false, true);
            }
            finally
            {
                ReleaseClaim();
            }
        }

        void EnqueueStartup(Action action)
        {
            lock (this)
                _pending++;
            try
            {
                _dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => InvokeWork(action)));
            }
            catch
            {
                NoteWorkFinished();
                throw;
            }
        }

        /// <summary>
        /// How many work items this scheduler is running on the calling thread right now.
        /// </summary>
        /// <remarks>It counts nested runs, which occur when a shutdown pumps the dispatcher from inside a work item.</remarks>
        protected override int ExecutingWorkDepth => _tExecuting;

        /// <summary>
        /// How many work items have been handed to the dispatcher and have not finished yet.
        /// </summary>
        protected override int PendingWork => _pending;

        /// <summary>
        /// Posts <paramref name="action"/> to the dispatcher at normal priority, without blocking and without running it inline.
        /// </summary>
        /// <remarks>Work that arrives after the shutdown began is dropped. An exception from the action goes to
        /// <see cref="Reactive.UnhandledException"/>. See semantics-cs.md 5.4.</remarks>
        /// <param name="action">The work to run on the dispatcher thread. Null does nothing.</param>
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
                _dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => InvokeWork(action)));
            }
            catch
            {
                NoteWorkFinished();
                throw;
            }
        }

        /// <summary>
        /// Wakes the dispatcher so the shutdown can finish once the queued work is done.
        /// </summary>
        /// <remarks>When nothing is pending and the caller is another thread, it posts the message that completes the
        /// shutdown on the dispatcher thread.</remarks>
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
                _dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(CompleteShutdown));
            }
            catch
            {
                CompleteShutdown();
                throw;
            }
        }

        /// <summary>
        /// Runs the queued work on the dispatcher thread when <see cref="Scheduler.Shutdown"/> is called there.
        /// </summary>
        /// <remarks>It pumps the dispatcher with a nested frame until nothing but the current work item is
        /// pending, so the call returns after the work that was queued before the shutdown has run.</remarks>
        protected override void DrainOnOwnerThread()
        {
            PumpUntilPendingEquals(_tExecuting);
        }

        /// <summary>
        /// Ends the dispatcher when this scheduler created it, and leaves it running when the scheduler attached to it.
        /// </summary>
        /// <remarks>See semantics-cs.md 3.7.</remarks>
        protected override void OnShutdownFinished()
        {
            var frame = _drainFrame;
            if (frame != null)
                frame.Continue = false;
            if (_ownsDispatcher)
            {
                _dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
            }
        }

        void InvokeWork(Action action)
        {
            _tExecuting++;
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
                _tExecuting--;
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
                if (HasStartedShutdown && !IsFinished && _pending <= _tExecuting)
                {
                    if (_tExecuting == 0)
                        complete = true;
                    if (_drainFrame != null && _pending <= _tExecuting)
                        _drainFrame.Continue = false;
                }
            }

            if (complete)
                CompleteShutdown();
        }

        void PumpUntilPendingEquals(int target)
        {
            while (true)
            {
                lock (this)
                {
                    if (_pending <= target)
                        return;
                    _drainFrame = new DispatcherFrame();
                }

                Dispatcher.PushFrame(_drainFrame);
                lock (this)
                {
                    if (_pending <= target)
                        return;
                }
            }
        }
    }
}