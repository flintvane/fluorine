using System;
using System.Collections.Generic;
using System.Threading;

namespace Fluorine
{
    /// <summary>
    /// The scheduler for one Blazor renderer. Reactions that refresh a component run on that renderer's
    /// synchronisation context, in order with its events and renders.
    /// </summary>
    /// <remarks>
    /// <para>Create one per circuit on Interactive Server, and one for the application on Interactive
    /// WebAssembly. <see cref="FluorineServiceCollectionExtensions.AddFluorine"/> registers it as a scoped service. Call
    /// <see cref="EnsureAttached"/> from a component, when <see cref="SynchronizationContext.Current"/> is
    /// the renderer context. Resolving it at process startup, before that context exists, does not attach.</para>
    /// <para>The context is an event loop, but on the server it is not one operating-system thread: each turn
    /// may run on a different thread-pool thread, one turn at a time. The scheduler therefore does not install
    /// itself on a thread. While a turn of this scheduler runs, <see cref="Scheduler.Current"/> returns it.
    /// On WebAssembly the renderer thread is stable, so <see cref="EnsureAttached"/> also installs it on that
    /// thread and <see cref="Scheduler.Current"/> keeps returning it after the turn.</para>
    /// <para><see cref="Scheduler.Queue(System.Action)"/> posts the work and returns. It never runs the work
    /// inline. One posted turn runs one item, so a render or an event already waiting on the context gets its
    /// turn between reactions. Work that throws is logged through <see cref="Reactive.UnhandledException"/>
    /// and the loop keeps going.</para>
    /// <para><see cref="Dispose"/> shuts the scheduler down. Call it when the circuit ends; the scoped
    /// registration does that. <see cref="Reactive.Shutdown"/> also reaches it, and that call shuts down every
    /// scheduler in the process, not only this circuit.</para>
    /// </remarks>
    /// <example>
    /// <code>
    /// builder.Services.AddFluorine();
    /// builder.Services.AddScoped(sp =&gt;
    /// {
    ///     var scheduler = sp.GetRequiredService&lt;BlazorScheduler&gt;();
    ///     scheduler.EnsureAttached();
    ///     return new Person(scheduler);
    /// });
    /// </code>
    /// </example>
    public class BlazorScheduler : Scheduler, IDisposable
    {
        readonly Queue<Action> _queue = new();
        SynchronizationContext _context;
        // Set instead of _context when the loop is not a synchronisation context (WasmScheduler).
        Action<Action> _post;
        int _attached;
        int _pumpPosted;
        int _draining;
        int _disposed;

        /// <summary>
        /// Creates a scheduler that attaches later, on the first <see cref="EnsureAttached"/> or
        /// <see cref="Enter"/>. Use this constructor for dependency injection.
        /// </summary>
        public BlazorScheduler() : base(false)
        {
        }

        /// <summary>
        /// Creates a scheduler for <paramref name="context"/> and attaches to it now.
        /// </summary>
        /// <remarks>The calling thread must be a turn of <paramref name="context"/>, because a WebAssembly
        /// host also installs the scheduler on that thread.</remarks>
        /// <param name="context">The renderer synchronisation context.</param>
        /// <exception cref="ReactiveException"><paramref name="context"/> is null, or this is WebAssembly and
        /// the calling thread already has a scheduler.</exception>
        public BlazorScheduler(SynchronizationContext context) : base(false)
        {
            if (context == null)
                throw new ReactiveException("BlazorScheduler requires a SynchronizationContext.");
            Attach(context);
        }

        /// <summary>
        /// Attaches to <see cref="SynchronizationContext.Current"/> if this scheduler is not attached yet.
        /// </summary>
        /// <remarks>
        /// <para>Call it from a component, for example in <c>OnInitialized</c>. A second call does nothing.
        /// On WebAssembly the renderer thread also gets the scheduler installed, so
        /// <see cref="Scheduler.Current"/> returns it from then on. On the server the scheduler is only
        /// announced: <see cref="Scheduler.Current"/> returns it inside <see cref="Enter"/> and inside work
        /// this scheduler runs.</para>
        /// </remarks>
        /// <exception cref="ReactiveException">No synchronisation context is current, or this is WebAssembly
        /// and the calling thread already has another scheduler.</exception>
        public void EnsureAttached()
        {
            if (Volatile.Read(ref _attached) != 0)
                return;
            lock (this)
            {
                if (_attached != 0)
                    return;
                var context = SynchronizationContext.Current;
                if (context == null)
                    throw new ReactiveException(
                        "BlazorScheduler requires the Blazor synchronization context. Attach it from a component, not at process startup.");
                Attach(context);
            }
        }

        /// <summary>
        /// Makes <see cref="Scheduler.Current"/> return this scheduler until the returned scope is disposed.
        /// </summary>
        /// <remarks>
        /// <para>The scope flows across an await and does not stick to a thread-pool thread. Dispose it at the
        /// end of the turn. On Interactive Server, wrap each circuit activity in it so a handler can call
        /// <c>new Reactor()</c> and pick this scheduler up. Work the scheduler itself runs is already inside
        /// a scope.</para>
        /// <para>The call attaches first. See <see cref="EnsureAttached"/>.</para>
        /// </remarks>
        /// <returns>A scope that restores the previous ambient scheduler.</returns>
        /// <exception cref="ReactiveException">No synchronisation context is current and this scheduler is not
        /// attached yet.</exception>
        public IDisposable Enter()
        {
            EnsureAttached();
            return PushAmbient(this);
        }

        /// <summary>
        /// Shuts this scheduler down: queued work runs, reactors still alive are disposed, and later work is
        /// dropped. A second call returns when the shutdown has finished.
        /// </summary>
        /// <remarks>
        /// <para>Called on a turn of the renderer context, it drains what is still queued before it returns,
        /// because waiting for a posted callback would deadlock the context. Called from another thread, it
        /// posts that drain and waits. It throws <see cref="ReactiveException"/> from inside a reaction, as
        /// <see cref="Scheduler.Shutdown"/> does.</para>
        /// <para>The scoped service is disposed with the circuit. Prefer that over
        /// <see cref="Reactive.Shutdown"/>, which finishes every scheduler in the process.</para>
        /// </remarks>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                if (!IsFinished)
                    Shutdown();
                return;
            }

            Shutdown();
        }

        /// <summary>
        /// True when this call is on a turn of the renderer context, or on the thread the scheduler was
        /// installed on.
        /// </summary>
        protected override bool IsOnLoop =>
            base.IsOnLoop
            || AmbientScheduler == this
            || (_context != null && SynchronizationContext.Current == _context);

        /// <summary>
        /// How many actions are queued and not yet running.
        /// </summary>
        protected override int PendingWork
        {
            get
            {
                lock (this)
                    return _queue.Count;
            }
        }

        /// <summary>
        /// Queues <paramref name="action"/> on the renderer context. One posted turn runs one action, so other
        /// work of the context gets a turn between reactions. The action is not run inline.
        /// </summary>
        /// <param name="action">The work to run. Null does nothing.</param>
        /// <exception cref="ReactiveException">The scheduler is not attached.</exception>
        protected override void Schedule(Action action)
        {
            if (action == null)
                return;
            if (_context == null && _post == null)
                throw new ReactiveException(
                    "BlazorScheduler is not attached. Call EnsureAttached on the renderer synchronization context.");

            var post = false;
            lock (this)
            {
                if (HasStartedShutdown)
                    return;
                _queue.Enqueue(action);
                if (_pumpPosted == 0 && _draining == 0)
                {
                    _pumpPosted = 1;
                    post = true;
                }
            }

            if (post)
                PostPump();
        }

        /// <summary>
        /// Posts a turn that drains the queue when the shutdown began away from the renderer context.
        /// </summary>
        protected override void OnShutdownRequested()
        {
            if (_context == null && _post == null)
            {
                CompleteShutdown();
                return;
            }

            var post = false;
            lock (this)
            {
                if (_draining != 0 || _pumpPosted != 0)
                    return;
                _pumpPosted = 1;
                post = true;
            }

            if (!post)
                return;
            try
            {
                PostToLoop(Pump);
            }
            catch
            {
                CompleteShutdown();
                throw;
            }
        }

        /// <summary>
        /// Runs every action still queued. Used when <see cref="Scheduler.Shutdown"/> is called on the
        /// renderer context, where waiting for a posted callback would deadlock.
        /// </summary>
        protected override void DrainOnOwnerThread()
        {
            lock (this)
                _draining++;
            try
            {
                while (true)
                {
                    Action work;
                    lock (this)
                    {
                        if (_queue.Count == 0)
                            return;
                        work = _queue.Dequeue();
                    }

                    Invoke(work);
                }
            }
            finally
            {
                lock (this)
                {
                    _draining--;
                    _pumpPosted = 0;
                }
            }
        }

        /// <summary>
        /// Attaches to a loop that is not a <see cref="SynchronizationContext"/>, such as the browser event loop
        /// on single-threaded WebAssembly. Marks this scheduler attached.
        /// </summary>
        /// <param name="post">Posts one callback to that loop. It must return at once and never run the callback inline.</param>
        protected void AttachToLoop(Action<Action> post)
        {
            if (post == null)
                throw new ArgumentNullException(nameof(post));
            _post = post;
            _attached = 1;
        }

        // Posts one callback to the attached loop: the synchronisation context, or the loop a derived
        // scheduler attached with AttachToLoop.
        void PostToLoop(Action callback)
        {
            var post = _post;
            if (post != null)
                post(callback);
            else
                _context.Post(_ => callback(), null);
        }

        void Attach(SynchronizationContext context)
        {
            // Install or announce before publishing the context. A failure leaves the scheduler
            // unattached, so a later EnsureAttached can try again.
            if (OperatingSystem.IsBrowser())
                InstallOnCurrentThread();
            else
                Announce();
            _context = context;
            _attached = 1;
        }

        void PostPump()
        {
            try
            {
                PostToLoop(Pump);
            }
            catch
            {
                lock (this)
                    _pumpPosted = 0;
                throw;
            }
        }

        // One queued action per posted turn. A render or an event posted ahead of the next action
        // then gets the context before the next reaction (semantics 11.9a, R-TRIG-4).
        void Pump()
        {
            if (IsFinished)
                return;

            Action work = null;
            lock (this)
            {
                if (_draining != 0 || _queue.Count == 0)
                    _pumpPosted = 0;
                else
                    work = _queue.Dequeue();
            }

            if (work != null)
                Invoke(work);

            var post = false;
            var complete = false;
            lock (this)
            {
                if (_draining != 0)
                    return;
                if (!IsFinished && _queue.Count > 0)
                    post = true;
                else
                {
                    _pumpPosted = 0;
                    if (HasStartedShutdown && !IsFinished)
                        complete = true;
                }
            }

            if (post)
                PostPump();
            else if (complete)
                CompleteShutdown();
        }

        void Invoke(Action work)
        {
            using (PushAmbient(this))
            {
                try
                {
                    work();
                }
                catch (Exception ex)
                {
                    Reactive.OnUnhandledException(ex);
                }
            }
        }
    }
}
