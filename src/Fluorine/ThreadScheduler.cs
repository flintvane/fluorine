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
    /// Create it with <see cref="CreateNew(string)"/>. Queueing never blocks. After <see cref="Scheduler.Shutdown"/>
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
        // The scheduled reactions and actions, ordered by due time and then by arrival (sequence number).
        // All fields below are guarded by lock (this).
        readonly SortedSet<TimedItem> _items = new(TimedItemComparer.Instance);
        readonly Dictionary<Reaction, TimedItem> _queued = new();
        // Reactions taken from _items whose run has not started yet. A trigger or suspension that arrives
        // in that window only changes the timing; the start of the run decides what happens with it.
        readonly Dictionary<Reaction, TimedItem> _starting = new();
        long _nextSequence;

        /// <summary>One queued reaction or one queued action.</summary>
        sealed class TimedItem
        {
            public long Due;
            public long Sequence;
            public Action Action;
            public Reaction Reaction;
        }

        // Due time first, then the sequence number. Sequence numbers are unique, so two different items
        // never compare equal and the set never drops one as a duplicate. Hash codes are not used.
        sealed class TimedItemComparer : IComparer<TimedItem>
        {
            public static readonly TimedItemComparer Instance = new();

            public int Compare(TimedItem x, TimedItem y)
            {
                if (ReferenceEquals(x, y)) return 0;
                int c = x.Due.CompareTo(y.Due);
                return c != 0 ? c : x.Sequence.CompareTo(y.Sequence);
            }
        }

        /// <summary>
        /// Starts a new thread named <paramref name="name"/> with a running loop and a scheduler on it.
        /// </summary>
        /// <param name="name">The thread name, shown in logs and debuggers.</param>
        /// <returns>The running scheduler.</returns>
        /// <exception cref="ArgumentException"><paramref name="name"/> is null or empty. No thread is created.</exception>
        public static ThreadScheduler CreateNew(string name)
        {
            ValidateSchedulerName(name);

            Exception error = null;
            ThreadScheduler created = null;
            var ready = new ManualResetEventSlim(false);
            var thread = new Thread(() =>
            {
                try
                {
                    created = new ThreadScheduler();
                    ready.Set();
                    created.RunLoop();
                }
                catch (Exception ex)
                {
                    error = ex;
                    created?.CompleteShutdown();
                    ready.Set();
                }
            });
            thread.IsBackground = true;
            thread.Name = name;
            thread.Start();
            ready.Wait();
            return error != null ? throw error : created;
        }

        /// <summary>
        /// Starts a new thread as <see cref="CreateNew(string)"/> does, then runs <paramref name="a"/> on it with
        /// <see cref="Scheduler.Run(System.Action)"/> and returns when it has finished.
        /// </summary>
        /// <remarks>
        /// If the action throws, the exception reaches the caller of <c>CreateNew</c> and is not logged; the new
        /// scheduler keeps running. See semantics-cs.md 4.2a.
        /// </remarks>
        /// <param name="name">The thread name, shown in logs and debuggers.</param>
        /// <param name="a">The action to run on the new thread, for example to create reactors there.</param>
        /// <returns>The running scheduler.</returns>
        /// <exception cref="ArgumentException"><paramref name="name"/> is null or empty. No thread is created.</exception>
        public static ThreadScheduler CreateNew(string name, Action a)
        {
            var r = CreateNew(name);
            r.Run(a);
            return r;
        }

        /// <inheritdoc/>
        public override void Queue(Action action)
        {
            if (action == null)
                return;
            long now = Now;
            lock (this)
            {
                if (IsFinishing)
                    return;
                AddAction(action, now);
                Monitor.Pulse(this);
            }
        }

        /// <inheritdoc/>
        public override void Queue(TimeSpan delay, Action action)
        {
            if (action == null)
                return;
            long due = Later(delay);
            lock (this)
            {
                if (IsFinishing)
                    return;
                AddAction(action, due);
                Monitor.Pulse(this);
            }
        }

        void AddAction(Action action, long due)
        {
            _items.Add(new TimedItem { Action = action, Due = due, Sequence = ++_nextSequence });
        }

        internal override void ModifyQueuePos(Reaction reaction, TimingChange change)
        {
            lock (this)
            {
                if (IsFinishing)
                    return;

                // Once Dispose() clears _lambda, Disposing stays true forever. Merge changes come from
                // Trigger and Suspend: ignoring them here guarantees they can neither postpone a pending
                // detaching run nor re-queue a reaction that has already detached. Non-merge changes
                // (Immediate from Dispose itself, and Unschedule from Run/Execute) still have to go through.
                if (reaction.Disposing && change.Merge)
                    return;

                Timing oldTiming = reaction._timing;
                Timing newTiming = oldTiming % change;
                reaction._timing = newTiming;

                if (_queued.TryGetValue(reaction, out var item))
                {
                    // Queued and waiting: take it out and put it back at its new place. It keeps its
                    // sequence number, so its place among items with the same due time stays the same.
                    _items.Remove(item);
                    if (newTiming.Queued)
                    {
                        item.Due = newTiming.EffectiveStart;
                        _items.Add(item);
                    }
                    else
                    {
                        _queued.Remove(reaction);
                    }
                }
                else if (_starting.ContainsKey(reaction))
                {
                    // Taken from the queue, run not started: TryStartRun looks at the new timing.
                }
                else if (!oldTiming.Queued && newTiming.Queued)
                {
                    item = new TimedItem
                    {
                        Reaction = reaction,
                        Due = newTiming.EffectiveStart,
                        Sequence = ++_nextSequence
                    };
                    _items.Add(item);
                    _queued.Add(reaction, item);
                }

                // The loop may be waiting for a later item, or for an empty queue.
                Monitor.Pulse(this);
            }
        }

        /// <inheritdoc/>
        protected override bool TryStartRun(Reaction reaction, long now)
        {
            lock (this)
            {
                _starting.TryGetValue(reaction, out var item);
                _starting.Remove(reaction);
                Timing timing = reaction._timing;
                if (!timing.Queued)
                    return false; // run inline by Execute, or otherwise taken away

                if (timing.EffectiveStart > now)
                {
                    // Suspended, or moved to a later start, after it was taken from the queue: wait again,
                    // with its original sequence number.
                    item ??= new TimedItem { Reaction = reaction, Sequence = ++_nextSequence };
                    item.Due = timing.EffectiveStart;
                    _items.Add(item);
                    _queued[reaction] = item;
                    return false;
                }

                // Reset at the start of the outermost run (semantics.md 16.9).
                reaction._timing = Timing.Unscheduled;
                if (_queued.TryGetValue(reaction, out var queued))
                {
                    _queued.Remove(reaction);
                    _items.Remove(queued);
                }
                return true;
            }
        }

        /// <summary>
        /// Requests the shutdown of this scheduler and wakes its loop, which ends the thread once the item that is
        /// running has returned. It does not wait. See <see cref="Scheduler.Shutdown"/>.
        /// </summary>
        public override void Shutdown()
        {
            if (RequestShutdown())
                if (!IsCurrentScheduler)
                    lock (this)
                        Monitor.PulseAll(this);
        }

        void RunLoop()
        {
            try
            {
                while (RunNext())
                    ;
            }
            catch (Exception ex)
            {
                Reactive.OnUnhandledException(ex);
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
            Reaction reaction = null;
            Action action = null;
            lock (this)
            {
                while (!IsFinishing)
                {
                    if (_items.Count == 0)
                    {
                        Monitor.Wait(this);
                        continue;
                    }

                    TimedItem item = _items.Min;
                    long now = Now;
                    if (item.Due > now) // First compare, not through the subtraction, as Due might be an extreme long, which would wrap around
                    {
                        // Not due yet. A pulse (a new or moved item, or shutdown) wakes the wait early.
                        long wait = item.Due - now;
                        Monitor.Wait(this, (int)Math.Min(wait, int.MaxValue));
                        continue;
                    }

                    _items.Remove(item);
                    if (item.Reaction != null)
                    {
                        _queued.Remove(item.Reaction);
                        _starting[item.Reaction] = item;
                        reaction = item.Reaction;
                    }
                    else
                    {
                        action = item.Action;
                    }
                    break;
                }

                if (IsFinishing)
                    return false;
            }

            if (reaction != null)
                Run(reaction);
            else
                Reactive.SafeInvoke(action);
            return true;
        }
    }
}
