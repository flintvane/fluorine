using System;
using System.Collections.Generic;
using System.Threading;

namespace Fluorine
{
    /// <summary>
    /// The scheduler of one Blazor Server circuit. Its items run on the circuit's renderer synchronization context
    /// (the Dispatcher): one at a time, in order with Blazor's own events and renders, but on whatever pool thread
    /// the dispatcher uses for that turn. A logical thread, not an OS thread.
    /// </summary>
    /// <remarks>
    /// Like <see cref="PooledScheduler"/> it binds no thread: <see cref="Scheduler.Current"/> is set around each item
    /// only. Created by DI (scoped, see AddFluorineServer) when a component first injects it, which happens on the
    /// dispatcher, so that is where the context is captured. Disposed with the circuit's scope.
    /// </remarks>
    internal sealed class CircuitScheduler : Scheduler, IDisposable
    {
        static readonly SendOrPostCallback Pump = state => ((CircuitScheduler)state).RunOne();
        static int _count;

        // Field initializers run before the base constructor, which installs the scheduler: fail before that.
        readonly SynchronizationContext _context = SynchronizationContext.Current
            ?? throw new ReactiveException("A circuit scheduler must be created on the circuit's dispatcher; inject it into a component");

        readonly Queue<Action> _queue = new();

        // 1 while a pump is posted or running. Guarantees one item at a time.
        int _scheduled;

        internal CircuitScheduler() => Name = "circuit-" + Interlocked.Increment(ref _count);

        public string Name { get; }

        public override string ToString() => Name;

        // Not bound to a thread: only announced, so Reactive.Shutdown reaches it.
        protected override void Install() => All.Add(this);

        // The logical-thread test: are we running inside the circuit's dispatcher?
        bool OnDispatcher => SynchronizationContext.Current == _context;

        protected internal override void Execute(Reaction reaction)
        {
            if (!OnDispatcher)
                throw new ReactiveException("A circuit scheduler can only execute on its circuit's dispatcher");
            var previous = SwapCurrent(this);
            try
            {
                base.Execute(reaction);
            }
            finally
            {
                SwapCurrent(previous);
            }
        }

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

        // Post, never Dispatcher.InvokeAsync: InvokeAsync runs inline when the dispatcher is idle or when called on it.
        void Start() => _context.Post(Pump, this);

        // One item per posted turn, so Blazor's own work interleaves with our items.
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

            Volatile.Write(ref _scheduled, 0);
            if ((HasQueued() || IsFinishing) && Interlocked.Exchange(ref _scheduled, 1) == 0)
                Start();
        }

        bool HasQueued()
        {
            lock (_queue)
                return _queue.Count > 0;
        }

        internal override void ModifyQueuePos(Reaction reaction, Timing newTiming)
        {
            // TODO - this is transitional. It does not respect the runIn method
            if (reaction != null)
                Queue(() => Run(reaction));
        }

        /// <summary>Requests the shutdown and returns. The shutdown finishes in a posted turn on the dispatcher.</summary>
        public override void Shutdown()
        {
            if (!RequestShutdown()) return;
            if (IsCurrentScheduler) return; // inside one of our items: RunOne completes it after the item
            if (Interlocked.Exchange(ref _scheduled, 1) == 0) Start();
        }

        /// <summary>Called when the circuit's scope is disposed. May be called more than once.</summary>
        public void Dispose() => Shutdown();
    }
}
