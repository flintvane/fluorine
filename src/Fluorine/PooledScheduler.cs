using System;
using System.Collections.Generic;
using System.Threading;

namespace Fluorine
{
    /// <summary>
    /// A scheduler without a thread of its own. It runs its queued items strictly one at a time, in order, and each
    /// item runs as a task on the .NET thread pool, so consecutive items may run on different threads.
    /// </summary>
    /// <remarks>
    /// <para>While an item runs, <see cref="Scheduler.Current"/> is this scheduler on the thread that runs it, so
    /// <c>new Reactor()</c> inside an item belongs to it. It follows the same rules as every other scheduler:
    /// queueing, reactions, <see cref="Scheduler.Run(System.Action)"/> and shutdown work as usual. At most one
    /// pooled scheduler exists at a time. Blocking inside an item, for example by calling
    /// <see cref="Scheduler.Run(System.Action)"/> on another scheduler, holds a pool thread.</para>
    /// </remarks>
    /// <example>
    /// <code>
    /// var pool = PooledScheduler.CreateNew("work");
    /// var reactor = new Reactor(pool);
    /// reactor.Add(() =&gt; Console.WriteLine(total.Value));
    /// </code>
    /// </example>
    public class PooledScheduler : Scheduler
    {
        static readonly WaitCallback Pump = state => ((PooledScheduler)state).RunOne();

        readonly protected Queue<Action> _queue = new();

        // 1 while a pool task is queued or running for this scheduler. Guarantees one item at a time.
        int _scheduled;

        protected PooledScheduler(string name) => Name = name;

        // Set when a pooled scheduler is present
        private static PooledScheduler TheOneAndOnly;

        /// <inheritdoc/>
        protected override void Install()
        {
            if (TheOneAndOnly != null)
                throw new ReactiveException("Cannot create two pool schedulers");
            TheOneAndOnly = this;
            All.Add(this);
        }

        /// <inheritdoc/>
        protected override void Uninstall()
        {
            base.Uninstall();
            TheOneAndOnly = null;
        }

        /// <summary>The name given to <see cref="CreateNew"/>, shown in logs and debuggers.</summary>
        public string Name { get; private set; }

        /// <summary>Returns <see cref="Name"/>.</summary>
        public override string ToString() => Name;

        /// <summary>
        /// Creates a scheduler that runs its items on the thread pool, one at a time. No thread is started or bound.
        /// </summary>
        /// <param name="name">The name of the scheduler, shown in logs and debuggers.</param>
        /// <returns>The running scheduler.</returns>
        /// <exception cref="ArgumentException"><paramref name="name"/> is null or empty.</exception>
        /// <exception cref="ReactiveException">A pooled scheduler already exists and has not finished its shutdown.</exception>
        public static PooledScheduler CreateNew(string name)
        {
            ValidateSchedulerName(name);
            return new PooledScheduler(name);
        }

        /// <summary>
        /// Adds <paramref name="action"/> to the queue and makes sure a pool task is going to run it. Work that
        /// arrives after the shutdown began is dropped.
        /// </summary>
        /// <param name="action">The work to run on this scheduler. Null does nothing.</param>
        public override void Queue(Action action)
        {
            if (action == null)
                return;
            lock (_queue)
            {
                if (IsFinishing)
                    return;
                _queue.Enqueue(action);
            }

            if (Interlocked.Exchange(ref _scheduled, 1) == 0)
                Start();
        }

        void Start() => ThreadPool.UnsafeQueueUserWorkItem(Pump, this);

        // One item per pool task. Items are chained: the next task starts only after this one has finished.
        void RunOne()
        {
            var previous = SwapCurrent(this);
            try
            {
                Action work;
                lock (_queue)
                    work = _queue.Count > 0 ? _queue.Dequeue() : null;
                if (work != null)
                    RunWhenNotShuttingDown(work);
                // A shutdown was requested: finish it here, on the logical thread, after the item.
                if (IsFinishing)
                    CompleteShutdown();
            }
            finally
            {
                SwapCurrent(previous);
                if (!IsFinishing)
                    Continue();
            }
        }

        void Continue()
        {
            if (HasQueued())
            {
                Start();
                return;
            }

            // Idle: release the flag, then look again, because Queue may have enqueued between the check
            // above and the release and found the flag still set.
            // Same for a shutdown requested in that window: Shutdown found the flag set and did not wake us.
            Volatile.Write(ref _scheduled, 0);
            if ((HasQueued() || IsFinishing) && Interlocked.Exchange(ref _scheduled, 1) == 0)
                Start();
        }

        bool HasQueued()
        {
            lock (_queue)
                return _queue.Count > 0;
        }

        internal override void Queue(Reaction reaction, TimeSpan runIn = default)
        {
            // TODO - this is transitional. It does not respect the runIn method
            if (reaction != null)
                Queue(() => Run(reaction));
        }

        /// <summary>
        /// Requests the shutdown of this scheduler and returns without waiting. Items that are still queued do not
        /// run; the item that is running finishes, and the shutdown finishes after it. See <see cref="Scheduler.Shutdown"/>.
        /// </summary>
        public override void Shutdown()
        {
            if (!RequestShutdown()) return;
            if (IsCurrentScheduler) return; // inside one of our items: RunOne completes it after the item
            if (Interlocked.Exchange(ref _scheduled, 1) == 0) Start(); // idle: wake it; busy: the running task sees the flag
        }
    }
}