using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Fluorine
{
    /// <summary>
    /// A scheduler with its own background thread and event loop. Use it for reactions and work that should
    /// stay off the UI thread, such as I/O or heavy computations.
    /// </summary>
    /// <remarks>
    /// Create it with <see cref="CreateNew"/>. Queueing never blocks. After <see cref="Scheduler.Shutdown"/>
    /// has finished, the thread ends. See semantics-cs.md 4.1–4.3.
    /// </remarks>
    /// <example>
    /// <code>
    /// var worker = ThreadScheduler.CreateNew("worker", () =&gt; Console.WriteLine("worker is up"));
    /// var reactor = new Reactor(worker);
    /// reactor.Computed(total, () =&gt; prices.Values.Sum());
    /// </code>
    /// </example>
    public sealed class ThreadScheduler : Scheduler
    {
        readonly Queue<Action> _queue = new();

        ThreadScheduler(bool announceImmediately) : base(announceImmediately)
        {
        }

        /// <summary>
        /// Starts a new thread named <paramref name="name"/> with a running loop and a scheduler on it.
        /// </summary>
        /// <remarks>
        /// <paramref name="initial"/> is the first message the new scheduler executes; no other work runs before it.
        /// The method returns once that message has finished, and the loop keeps running. If the action throws,
        /// the exception goes to <see cref="Reactive.UnhandledException"/> and the scheduler is still returned.
        /// When the thread cannot be brought up, the platform exception reaches the caller unchanged.
        /// See semantics-cs.md 4.2 and 5.2.
        /// </remarks>
        /// <param name="name">The thread name, shown in logs and debuggers.</param>
        /// <param name="initial">Optional first action on the new thread, for example to create reactors there.</param>
        /// <returns>The running scheduler.</returns>
        /// <exception cref="ReactiveException"><paramref name="name"/> is null or empty. No thread is created.</exception>
        public static ThreadScheduler CreateNew(string name, Action initial = null)
        {
            return StartOwnedThread(
                name,
                null,
                typeof(ThreadScheduler),
                () => new ThreadScheduler(false),
                (scheduler, action) => scheduler.EnqueueStartup(action),
                scheduler => scheduler.RunLoop(),
                initial);
        }

        void EnqueueStartup(Action action)
        {
            lock (this)
            {
                _queue.Enqueue(action);
                Monitor.Pulse(this);
            }
        }

        /// <inheritdoc/>
        protected override void Schedule(Action action)
        {
            if (action == null)
                return;
            lock (this)
            {
                if (HasStartedShutdown)
                    return;
                _queue.Enqueue(action);
                Monitor.Pulse(this);
            }
        }

        /// <inheritdoc/>
        protected override void OnShutdownRequested()
        {
            lock (this)
                Monitor.PulseAll(this);
        }

        /// <inheritdoc/>
        protected override void DrainOnOwnerThread()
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
                InvokeWork(work);
            }
        }

        void RunLoop()
        {
            while (RunNext())
            {
            }
            CompleteShutdown();
        }

        // One item per call, in its own frame. While the loop waits for the next item, no stack
        // slot still refers to the previous one, so a finished run does not keep its reaction and
        // that reaction's reactor reachable (semantics.md 12.13). A local in RunLoop itself can
        // stay reported live by the JIT, in Debug builds, even after it is set to null.
        [MethodImpl(MethodImplOptions.NoInlining)]
        bool RunNext()
        {
            Action work;
            lock (this)
            {
                while (_queue.Count == 0 && !HasStartedShutdown)
                    Monitor.Wait(this);
                if (_queue.Count == 0)
                    return false;
                work = _queue.Dequeue();
            }
            InvokeWork(work);
            return true;
        }

        void InvokeWork(Action work)
        {
            try
            {
                work?.Invoke();
            }
            catch (Exception ex)
            {
                Reactive.OnUnhandledException(ex);
            }
        }
    }
}
