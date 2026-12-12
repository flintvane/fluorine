using System;
using System.Collections.Generic;
using System.Threading;

namespace Fluorine
{
    /// <summary>
    /// Runs reactions and queued actions on one thread, in order. Every reactor is tied to a scheduler; pick
    /// <see cref="ThreadScheduler"/> for a background thread, or the WPF or WinForms scheduler for a UI thread.
    /// </summary>
    /// <remarks>
    /// <para>A thread has at most one scheduler, of any type, and it stays the same object for as long as the
    /// thread lives. <see cref="Current"/> finds the scheduler of the calling thread. Schedulers never block
    /// or delay each other, and one scheduler can serve many reactors. Schedulers are meant to live as long as
    /// the application.</para>
    /// <para>To write your own, derive from this class, construct it on the thread it owns, and implement
    /// <see cref="Queue(System.Action)"/>. Take part in shutdown through <see cref="OnShutdownRequested"/>,
    /// <see cref="DrainOnOwnerThread"/>, <see cref="OnShutdownFinished"/>, <see cref="AcceptWork"/> and
    /// <see cref="CompleteShutdown"/>. <see cref="ThreadScheduler"/> is a compact example.
    /// See semantics-cs.md 3.1–3.16.</para>
    /// </remarks>
    /// <example>
    /// <code>
    /// var io = ThreadScheduler.CreateNew("io");
    /// io.Queue(() =&gt; File.WriteAllText(path, text.Value));
    /// // at exit, after the work is done:
    /// io.Shutdown();
    /// </code>
    /// </example>
    public abstract class Scheduler
    {
        [ThreadStatic] static Scheduler _tCurrent;

        [ThreadStatic] static Type _tClaimType;

        [ThreadStatic] static int _tDrainDepth;

        static readonly object StaticLock = new();
        static readonly Dictionary<Thread, Scheduler> ByThread = new();
        static readonly List<Scheduler> All = [];

        // Reactors created with keepAlive: true (the default) are held strongly until they are
        // disposed or the scheduler shuts down. Reactors created with keepAlive: false are held
        // only through their own WeakReference handle (semantics.md 12.13). Dead handles are
        // pruned on add once the set has doubled since the last prune, so the set stays
        // proportional to the live weak reactors. Both sets are guarded by lock (this).
        readonly HashSet<Reactor> _reactors = [];
        readonly HashSet<WeakReference<Reactor>> _weakReactors = [];
        int _weakPruneAt = MinWeakPrune;
        const int MinWeakPrune = 32;
        readonly ManualResetEventSlim _finished = new(false);

        const int StateRunning = 0;
        const int StateShuttingDown = 1;
        const int StateFinished = 2;

        int _state;
        Thread _ownerThread;

        /// <summary>
        /// Creates the scheduler and installs it on the calling thread, which becomes the thread it owns.
        /// Call it from that thread.
        /// </summary>
        /// <remarks>
        /// The scheduler is announced to <see cref="Reactive"/>, so <see cref="Reactive.Shutdown"/> reaches it,
        /// and <see cref="Current"/> and <see cref="ForThread"/> find it. See semantics-cs.md 3.6, 3.9 and 3.13.
        /// </remarks>
        /// <exception cref="ReactiveException">The calling thread already has a scheduler.</exception>
        protected Scheduler() : this(true)
        {
        }

        internal Scheduler(bool announceImmediately)
        {
            if (announceImmediately)
                InstallOnCurrentThread();
        }

        /// <summary>
        /// The scheduler of the calling thread, or null when it has none.
        /// </summary>
        /// <remarks>
        /// <see cref="Reactor()"/> uses it. It stays set during a shutdown and is null once the shutdown has
        /// finished. See semantics-cs.md 3.6.
        /// </remarks>
        public static Scheduler Current => _tCurrent;

        /// <summary>
        /// Looks up the scheduler of another thread.
        /// </summary>
        /// <remarks>See semantics-cs.md 3.13.</remarks>
        /// <param name="thread">The thread to look up.</param>
        /// <returns>The scheduler of <paramref name="thread"/>, or null when it has none or its scheduler has shut down.</returns>
        public static Scheduler ForThread(Thread thread)
        {
            if (thread == null)
                return null;
            lock (StaticLock)
            {
                if (ByThread.TryGetValue(thread, out var scheduler))
                    return scheduler;
                return null;
            }
        }

        /// <summary>
        /// The thread this scheduler is installed on, for derived schedulers.
        /// </summary>
        protected Thread OwnerThread => _ownerThread;

        /// <summary>
        /// True when the calling thread is the thread this scheduler is installed on. Derived schedulers use it to
        /// decide between running work directly during shutdown and posting it to the loop.
        /// </summary>
        protected bool IsOwnerThread => _ownerThread != null && Thread.CurrentThread == _ownerThread;

        internal bool HasStartedShutdown => Volatile.Read(ref _state) >= StateShuttingDown;

        internal bool IsFinished => Volatile.Read(ref _state) == StateFinished;

        /// <summary>
        /// Runs <paramref name="reaction"/> synchronously on the calling thread, with its reads recorded. This is the
        /// only way for a scheduler to run a reaction.
        /// </summary>
        /// <remarks>
        /// <see cref="Queue(Reaction)"/> hands exactly this call to <see cref="Queue(System.Action)"/>, so a derived
        /// scheduler rarely calls it directly. An exception from the reaction is logged.
        /// See semantics-cs.md 3.4 and 3.5.
        /// </remarks>
        /// <param name="reaction">The reaction to run.</param>
        /// <exception cref="ReactiveException">Another reaction is running on this thread, which means the
        /// scheduler runs a nested message pump.</exception>
        protected void Run(Reaction reaction)
            => reaction.Run();
        
        /// <summary>
        /// Queues one run of <paramref name="reaction"/>. The library calls it when a reaction is triggered.
        /// </summary>
        /// <remarks>
        /// It never runs the reaction inline and raises no exception of its own. After the shutdown has begun,
        /// the run is not queued. See semantics-cs.md 3.2.
        /// </remarks>
        /// <param name="reaction">The reaction to run.</param>
        public void Queue(Reaction reaction)
        {
            if (reaction == null)
                return;
            Queue(() => Run(reaction));
        }

        /// <summary>
        /// Finishes this scheduler: it runs everything still queued, disposes the reactors that are still
        /// alive, and returns when that is done. Use <see cref="Reactive.Shutdown"/> to finish all schedulers at once.
        /// </summary>
        /// <remarks>
        /// <para>After the shutdown has begun, new runs and actions are no longer queued. Called on the thread of
        /// the scheduler itself, outside a reaction, it processes what is still open before it returns. It can be
        /// called from any thread; a second call starts nothing new and returns when the shutdown has finished.</para>
        /// <para>Afterwards the scheduler is removed from its thread, so <see cref="Current"/> is null there. A
        /// scheduler created by <c>CreateNew</c> ends its loop; one attached to an existing loop leaves that loop
        /// running. See semantics-cs.md 3.6–3.8.</para>
        /// </remarks>
        /// <exception cref="ReactiveException">Called from inside a reaction, paused or not.</exception>
        public void Shutdown()
        {
            ThrowIfInsideReaction();
            RequestShutdown();
            if (IsOwnerThread)
                DrainAndFinishOnOwnerThread();
            if (_tDrainDepth > 0 && IsOwnerThread)
                return;
            _finished.Wait();
        }

        internal static Scheduler[] SnapshotAll()
        {
            lock (StaticLock)
                return [.. All];
        }

        internal void RequestShutdown()
        {
            lock (this)
            {
                if (_state >= StateShuttingDown)
                    return;
                _state = StateShuttingDown;
            }

            OnShutdownRequested();
        }

        internal void WaitUntilFinished()
        {
            _finished.Wait();
        }

        internal void DrainAndFinishOnOwnerThread()
        {
            if (!IsOwnerThread)
                return;
            if (_tDrainDepth > 0)
                return;
            _tDrainDepth++;
            try
            {
                DrainOnOwnerThread();
                CompleteShutdown();
            }
            finally
            {
                _tDrainDepth--;
            }
        }

        internal bool TryAddReactor(Reactor reactor)
        {
            lock (this)
            {
                if (_state >= StateShuttingDown)
                    return false;
                var handle = reactor.WeakHandle;
                if (handle == null)
                {
                    _reactors.Add(reactor);
                    return true;
                }

                if (_weakReactors.Count >= _weakPruneAt)
                {
                    _weakReactors.RemoveWhere(w => !w.TryGetTarget(out _));
                    _weakPruneAt = Math.Max(MinWeakPrune, _weakReactors.Count * 2);
                }

                _weakReactors.Add(handle);
                return true;
            }
        }

        internal void RemoveReactor(Reactor reactor)
        {
            lock (this)
            {
                var handle = reactor.WeakHandle;
                if (handle == null)
                    _reactors.Remove(reactor);
                else
                    _weakReactors.Remove(handle);
            }
        }

        /// <summary>
        /// Places <paramref name="action"/> in the queue of this scheduler, to be executed later on its own thread.
        /// Implement it in a derived scheduler.
        /// </summary>
        /// <remarks>
        /// Never run the action inline, and never block. <see cref="Queue(Fluorine.Reaction)"/> and
        /// <see cref="Queue(Reaction)"/> hand all their work to this method. Use <see cref="AcceptWork"/> to drop
        /// work that arrives after the shutdown began. See semantics-cs.md 3.2–3.4.
        /// </remarks>
        /// <param name="action">The work to execute on the scheduler's thread.</param>
        public abstract void Queue(Action action);

        /// <summary>
        /// Called once when the shutdown begins. Override it to wake the loop, so it can drain its queue and
        /// call <see cref="CompleteShutdown"/>.
        /// </summary>
        protected virtual void OnShutdownRequested()
        {
        }

        /// <summary>
        /// Runs everything still queued, on the thread of the scheduler. Override it so that a shutdown called on
        /// that thread can finish without returning to the loop.
        /// </summary>
        /// <remarks>The base calls it from <see cref="Shutdown"/> on the owner thread, followed by
        /// <see cref="CompleteShutdown"/>. See semantics-cs.md 3.8.</remarks>
        protected virtual void DrainOnOwnerThread()
        {
        }

        /// <summary>
        /// Called once when the shutdown has finished, after the reactors are disposed and the scheduler is
        /// removed from its thread. Override it to end a loop the scheduler created.
        /// </summary>
        /// <remarks>See semantics-cs.md 3.7.</remarks>
        protected virtual void OnShutdownFinished()
        {
        }

        /// <summary>
        /// How many work items are running on the calling thread right now. Derived schedulers override it to
        /// report their own bookkeeping. The base returns zero.
        /// </summary>
        protected virtual int ExecutingWorkDepth => 0;

        /// <summary>
        /// How many work items are queued and not yet run. Derived schedulers override it to report their own
        /// bookkeeping. The base returns zero.
        /// </summary>
        protected virtual int PendingWork => 0;

        /// <summary>
        /// Tells a derived scheduler whether new work may still be queued.
        /// </summary>
        /// <returns>True until the shutdown has begun.</returns>
        protected bool AcceptWork()
        {
            lock (this)
                return _state < StateShuttingDown;
        }

        /// <summary>
        /// Marks the shutdown as finished: disposes the reactors of this scheduler that are still alive, removes the scheduler from its
        /// thread, calls <see cref="OnShutdownFinished"/> and releases every waiting <see cref="Shutdown"/>.
        /// </summary>
        /// <remarks>Call it from the loop once the queue is empty after the shutdown began. A second call does
        /// nothing. See semantics-cs.md 3.8.</remarks>
        protected void CompleteShutdown()
        {
            lock (this)
            {
                if (_state == StateFinished)
                    return;
                _state = StateFinished;
            }

            DisposeAllReactors();
            Uninstall();
            OnShutdownFinished();
            _finished.Set();
        }

        /// <summary>
        /// Installs this scheduler on the calling thread and announces it, as the protected constructor does.
        /// </summary>
        /// <exception cref="ReactiveException">The calling thread already has another scheduler.</exception>
        protected void InstallOnCurrentThread()
        {
            AdoptCurrentThread(true);
        }

        internal void BindWithoutPublishing()
        {
            AdoptCurrentThread(false);
        }

        internal void Publish()
        {
            var thread = _ownerThread;
            lock (StaticLock)
            {
                if (ByThread.TryGetValue(thread, out var mapped) && mapped != this)
                {
                    if (_tCurrent == this)
                        _tCurrent = null;
                    _ownerThread = null;
                    throw AlreadyHas(mapped.GetType(), GetType());
                }

                ByThread[thread] = this;
                if (!All.Contains(this))
                    All.Add(this);
            }
        }

        internal void AbandonUnstarted()
        {
            RequestShutdown();
            CompleteShutdown();
        }

        internal static void ClaimCurrentThread(Type schedulerType)
        {
            ThrowIfOccupied(schedulerType);
            _tClaimType = schedulerType;
        }

        internal static void ReleaseClaim()
        {
            _tClaimType = null;
        }

        // The first message is queued before publication. Reactive.Shutdown can see a
        // scheduler as soon as it is announced, which is before CreateNew returns.
        /// <summary>
        /// Implements <c>CreateNew</c> for a scheduler that owns its thread: starts a named background thread,
        /// constructs the scheduler there, runs <paramref name="initial"/> as its first message, and returns once
        /// that message has finished.
        /// </summary>
        /// <remarks>
        /// An exception from <paramref name="initial"/> goes to <see cref="Reactive.UnhandledException"/>, and the
        /// scheduler is still returned. When the thread or scheduler cannot be brought up, that exception is
        /// passed back to the caller. See semantics-cs.md 4.2 and 5.2.
        /// </remarks>
        /// <typeparam name="T">The scheduler type.</typeparam>
        /// <param name="name">The thread name.</param>
        /// <param name="apartment">The COM apartment of the new thread, or null to keep the default.</param>
        /// <param name="schedulerType">The scheduler type, used to reject a second scheduler on the thread.</param>
        /// <param name="construct">Creates the scheduler on the new thread.</param>
        /// <param name="enqueueFirst">Queues the first message on the scheduler before it is published.</param>
        /// <param name="runLoop">Runs the loop of the scheduler until it ends.</param>
        /// <param name="initial">The first action, or null.</param>
        /// <returns>The running scheduler.</returns>
        /// <exception cref="ReactiveException"><paramref name="name"/> is null or empty.</exception>
        protected static T StartOwnedThread<T>(
            string name,
            ApartmentState? apartment,
            Type schedulerType,
            Func<T> construct,
            Action<T, Action> enqueueFirst,
            Action<T> runLoop) where T : Scheduler
        {
            if (string.IsNullOrEmpty(name))
                throw new ReactiveException("CreateNew requires a thread name.");

            Exception error = null;
            T created = null;
            var ready = new ManualResetEventSlim(false);
            var thread = new Thread(() =>
            {
                T scheduler = null;
                try
                {
                    ClaimCurrentThread(schedulerType);
                    try
                    {
                        scheduler = construct();
                        scheduler.BindWithoutPublishing();
                        enqueueFirst(scheduler, ready.Set);
                        scheduler.Publish();
                        created = scheduler;
                    }
                    catch (Exception ex)
                    {
                        error = ex;
                        try
                        {
                            scheduler?.AbandonUnstarted();
                        }
                        catch (Exception nested)
                        {
                            error = new AggregateException(ex, nested);
                        }

                        ReleaseClaim();
                        ready.Set();
                        return;
                    }

                    try
                    {
                        runLoop(scheduler);
                    }
                    catch (Exception ex)
                    {
                        Reactive.OnUnhandledException(ex);
                        try
                        {
                            if (!scheduler.IsFinished)
                                scheduler.AbandonUnstarted();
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
                    ReleaseClaim();
                    ready.Set();
                }
            });

            thread.IsBackground = true;
            thread.Name = name;
            // Only the Windows UI schedulers ask for an apartment (STA); other threads keep the default.
            if (apartment.HasValue)
            {
#pragma warning disable CA1416
                thread.SetApartmentState(apartment.Value);
#pragma warning restore CA1416
            }

            thread.Start();
            ready.Wait();

            return error != null ? throw error : created;
        }

        static void ThrowIfOccupied(Type incoming)
        {
            var existing = _tCurrent;
            if (existing == null)
            {
                lock (StaticLock)
                {
                    if (ByThread.TryGetValue(Thread.CurrentThread, out var mapped))
                        existing = mapped;
                }
            }

            if (existing != null)
                throw AlreadyHas(existing.GetType(), incoming);
            if (_tClaimType != null)
                throw AlreadyHas(_tClaimType, incoming);
        }

        static ReactiveException AlreadyHas(Type existing, Type incoming)
        {
            if (existing == incoming)
                return new ReactiveException("This thread already has a scheduler.");
            return new ReactiveException("This thread already has a scheduler of another type.");
        }

        void AdoptCurrentThread(bool publish)
        {
            var thread = Thread.CurrentThread;
            if (_tCurrent != null && _tCurrent != this)
                throw AlreadyHas(_tCurrent.GetType(), GetType());

            lock (StaticLock)
            {
                if (ByThread.TryGetValue(thread, out var mapped) && mapped != this)
                    throw AlreadyHas(mapped.GetType(), GetType());

                _ownerThread = thread;
                _tCurrent = this;
                _tClaimType = null;
                if (!publish)
                    return;

                ByThread[thread] = this;
                if (!All.Contains(this))
                    All.Add(this);
            }
        }

        void DisposeAllReactors()
        {
            List<Reactor> snapshot;
            lock (this)
            {
                snapshot = new List<Reactor>(_reactors.Count + _weakReactors.Count);
                snapshot.AddRange(_reactors);
                foreach (var handle in _weakReactors)
                {
                    if (handle.TryGetTarget(out var reactor))
                        snapshot.Add(reactor);
                }

                _reactors.Clear();
                _weakReactors.Clear();
            }

            foreach (var t in snapshot)
                t.DisposeFromShutdown();
        }

        void Uninstall()
        {
            if (_tCurrent == this)
                _tCurrent = null;
            lock (StaticLock)
            {
                if (_ownerThread != null && ByThread.TryGetValue(_ownerThread, out var mapped) && mapped == this)
                    ByThread.Remove(_ownerThread);
                All.Remove(this);
            }
        }

        static void ThrowIfInsideReaction()
        {
            if (Reaction.Current == null)
                return;
            throw new ReactiveException("Cannot shut down from inside a reaction.");
        }

        /// <summary>
        /// Invokes the provided action on the scheduler and waits for it to finish.
        /// </summary>
        /// <param name="action">Action to be performed</param>
        /// <exception cref="Exception">Any exception occuring on the other thread is retrieved and reposted to this caller</exception>
        public void Execute(Action action)
        {
            Exception error = null;
            // We wrap it ourselves so we can pass an exception back to the called if it were to occur
            if (action != null)
            {
                var ready = new ManualResetEventSlim(false);
                Queue(() =>
                {
                    try
                    {
                        action();
                    }
                    catch (Exception ex)
                    {
                        error = ex;
                    }
                    finally
                    {
                        ready.Set();
                    }
                });
                ready.Wait();
            }

            if (error != null)
                throw error;
        }

        /// <summary>
        /// Invokes the provided function on the scheduler and waits for it to finish. Returns the result when done.
        /// </summary>
        /// <param name="action">Function to be called</param>
        /// <exception cref="Exception">Any exception occuring on the other thread is retrieved and reposted to this caller</exception>
        public T Execute<T>(Func<T> action)
        {
            Exception error = null;
            T result = default;
            // We wrap it ourselves so we can pass an exception back to the called if it were to occur
            if (action != null)
            {
                var ready = new ManualResetEventSlim(false);
                Queue(() =>
                {
                    try
                    {
                        result = action.Invoke();
                    }
                    catch (Exception ex)
                    {
                        error = ex;
                    }
                    finally
                    {
                        ready.Set();
                    }
                });
                ready.Wait();
            }

            if (error != null)
                throw error;
            return result;
        }
    }
}