using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
#if NET48
using System.Runtime.InteropServices;
#endif
using System.Threading;

namespace Fluorine;

/// <summary>
/// Runs reactions and queued actions on one thread, in order. Every reactor is tied to a scheduler; pick
/// <see cref="ThreadScheduler"/> for a background thread, or the WPF or WinForms scheduler for a UI thread.
/// </summary>
/// <remarks>
/// <para>A thread has at most one scheduler, of any type, and it stays the same object for as long as the
/// thread lives. <see cref="Current"/> finds the scheduler of the calling thread. Schedulers never block
/// or delay each other, and one scheduler can serve many reactors. Schedulers are meant to live as long as
/// the application.</para>
/// <para>To write your own, derive from this class and construct it on the thread it owns. The base class keeps
/// the queue, with its delays and suspensions, so every scheduler honours timed runs. Override
/// <see cref="OnQueueModified"/> to wake your loop, take due items with <see cref="Dequeue"/> and run them with
/// <see cref="RunObject"/>. Take part in shutdown through <see cref="InitiateShutdown"/>,
/// <see cref="IsFinishing"/> and <see cref="FinishShutdown"/>. <see cref="ThreadScheduler"/> is a compact example.</para>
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
    
    // if associated with one thread, we store it here (null for poolschedulers)
    internal Thread _thread;
    
    static readonly object StaticLock = new();
    internal static readonly List<Scheduler> All = [];

    // Reactors created with keepAlive: true (the default) are held strongly until they are
    // disposed or the scheduler shuts down. Reactors created with keepAlive: false are held
    // only through their own WeakReference handle (semantics.md 12.13). Dead handles are
    // pruned on add once the set has doubled since the last prune, so the set stays
    // proportional to the live weak reactors. Both sets are guarded by lock (this).
    readonly HashSet<Reactor> _reactors = [];
    readonly HashSet<WeakReference<Reactor>> _weakReactors = [];
    int _weakPruneAt = MinWeakPrune;
    const int MinWeakPrune = 32;

    volatile bool _finishing;

    /// <summary>
    /// True once a shutdown has been requested. Derived schedulers use it to drop work from then on.
    /// </summary>
    protected internal bool IsFinishing => _finishing;

    /// <summary>
    /// Set when the shutdown has finished. <see cref="FinishShutdown"/> sets it; code that waits for the
    /// end of the shutdown waits on it.
    /// </summary>
    protected readonly ManualResetEventSlim _finished = new(false);

    internal bool IsFinished => _finished.IsSet;

    // The reaction running on this scheduler, and its pause count. Reached through Scheduler.Current.
    internal Reaction CurrentReaction;
    internal Reaction Recording;
    internal void ContinueRecording()
    {
        if (Recording != null) throw new ReactiveException("Cannot continue a reaction on top of an already recording one");
        Recording = CurrentReaction;
    }

    internal Scheduler PauseRecording()
    {
        if (Recording == null) return null;
        Recording = null;
        return this;
    }
    
    #region Action/Reaction Queue

    sealed class QueuedAction : QueuedItem
    {
        public Action Action;
    }

    /// <summary>
    /// Called when the queue has changed: an item was added, a reaction moved to another due time, or a
    /// reaction was removed. A derived scheduler overrides it to wake or post its loop, so the loop looks at
    /// the queue again. The default implementation does nothing.
    /// </summary>
    /// <remarks>
    /// It is called while the scheduler is locked (<c>lock (this)</c>), so it must not wait, and it should not
    /// run items itself. It is also called when the change does not affect the head of the queue.
    /// </remarks>
    // Called when the queue got a head modification
    // this is called under lock and by default doesn't wake anything up
    protected virtual void OnQueueModified()
    {
    }

    // Intrusive binary min-heap ordered by QueuedItem.CompareTo: earliest Due, then lowest Sequence.
    // Slots past _heapCount are null, and an item's HeapIndex is -1 once it leaves, so the array
    // does not keep a finished reaction, action or weak node alive.
    QueuedItem[] _heap;
    int _heapCount;
    long _nextSequence;

    /// <summary>
    /// True when nothing is queued, neither a reaction nor an action. Read it under <c>lock (this)</c>.
    /// </summary>
    protected bool QueueEmpty => _heapCount == 0;

    /// <summary>
    /// Tells whether anything is queued, and if so, when the earliest item is due. Call it under <c>lock (this)</c>.
    /// </summary>
    /// <param name="due">The due time of the earliest item, as <see cref="Now"/> measures time, possibly in the
    /// future; 0 when nothing is queued.</param>
    /// <returns>True when at least one item is queued.</returns>
    protected bool HasQueued(out long due)
    {
        if (_heapCount == 0)
        {
            due = 0;
            return false;
        }

        due = _heap[0].Due;
        return true;
    }


    /// <summary>
    /// Applies <paramref name="change"/> to <paramref name="reaction"/> and updates its position in the queue.
    /// The library calls it when a reaction is triggered, suspended, run or disposed.
    /// </summary>
    /// <remarks>
    /// It never runs the reaction inline and raises no exception of its own. After the shutdown has begun,
    /// the run is not queued. A merge change (from a trigger or a suspension) is ignored on a reaction that
    /// is being disposed.
    /// </remarks>
    /// <param name="reaction">The reaction to run.</param>
    /// <param name="change">Computes the new timing from the current one. Called under the scheduler lock,
    /// so it must not lock registers or reactors or run user code.</param>
    internal virtual void Requeue(Reaction reaction, TimingChange change)
    {
        var m = Reactive.Monitor;
        MonitorQueueChange qChange = MonitorQueueChange.Ignored;
        Timing reportedTiming = default;
        lock (this)
        {
            if (IsFinishing)
            {
                reportedTiming = reaction._timing;
                goto Notify;
            }

            // Once Dispose() clears _lambda, Disposing stays true forever. Merge changes come from
            // Trigger and Suspend: ignoring them here guarantees they can neither postpone a pending
            // detaching run nor re-queue a reaction that has already detached. Non-merge changes
            // (Immediate from Dispose itself, and Unschedule from Run/Execute) still have to go through.
            if (reaction.Disposing && change.Merge)
            {
                reportedTiming = reaction._timing;
                goto Notify;
            }

            var oldTiming = reaction._timing;
            var newTiming = oldTiming % change;
            var wasQueued = oldTiming.Queued;
            var nowQueued = newTiming.Queued;
            reportedTiming = newTiming;

            // A suspension of a reaction that is not queued changes nothing the scheduler can see.
            if (!wasQueued && !nowQueued)
            {
                reaction._timing = newTiming;
                reaction.Due = newTiming.EffectiveStart;
                qChange = MonitorQueueChange.TimingOnly;
                goto Notify;
            }

            var weak = reaction._reactor.WeakHandle != null;
            QueuedItem item;
            if (weak)
            {
                // The heap holds the cached WeakReaction, never the Reaction itself (semantics.md 12.13).
                var entry = reaction._weakEntry;
                if (entry == null)
                {
                    if (!nowQueued)
                    {
                        reaction._timing = newTiming;
                        reaction.Due = newTiming.EffectiveStart;
                        qChange = MonitorQueueChange.TimingOnly;
                        goto Notify;
                    }

                    entry = new WeakReaction(reaction);
                    reaction._weakEntry = entry;
                }

                item = entry;
            }
            else
            {
                item = reaction;
            }

            var oldDue = item.Due;
            if (!wasQueued)
                reaction.Sequence = ++_nextSequence;
            reaction._timing = newTiming;
            reaction.Due = newTiming.EffectiveStart;
            if (weak && nowQueued)
                item.CopyFrom(reaction);

            if (!nowQueued)
            {
                if (item.HeapIndex >= 0)
                {
                    HeapRemoveAt(item.HeapIndex);
                    OnQueueModified();
                }

                qChange = MonitorQueueChange.Unscheduled;
                goto Notify;
            }

            if (item.HeapIndex < 0)
            {
                HeapPush(item);
                OnQueueModified();
                qChange = MonitorQueueChange.Queued;
                goto Notify;
            }

            // Already queued. Sequence stays, so only a new due time moves the node.
            if (item.Due != oldDue)
            {
                HeapFix(item.HeapIndex);
                OnQueueModified();
                qChange = item.Due < oldDue ? MonitorQueueChange.MovedEarlier : MonitorQueueChange.MovedLater;
            }
            else
            {
                qChange = MonitorQueueChange.Unchanged;
            }
        }
    Notify:
        if (m != null)
        {
            MonitorHooks.ReactionQueued(
                m,
                reaction,
                this,
                MonitorHooks.QueueCause,
                qChange,
                MonitorHooks.QueueSourceRegister,
                MonitorHooks.QueueDelayMs,
                reportedTiming.StartAt,
                reportedTiming.SuspendUntil,
                reportedTiming.EffectiveStart);
        }
    }

    /// <summary>
    /// Removes and returns the earliest item if its due time is at or before <paramref name="now"/>.
    /// Call it under <c>lock (this)</c>, and pass the result to <see cref="RunObject"/>.
    /// </summary>
    /// <param name="now">The current time, usually <see cref="Now"/>.</param>
    /// <param name="nextDue">When nothing is returned: the due time of the earliest item if it is still in the
    /// future, or <see cref="long.MaxValue"/> when the queue is empty. Otherwise 0.</param>
    /// <returns>The earliest item when it is due: a <see cref="Reaction"/> or an <see cref="System.Action"/>.
    /// Null when the queue is empty or its earliest item is still in the future.</returns>
    protected object Dequeue(long now, out long nextDue)
    {
        while (_heapCount > 0)
        {
            var item = _heap[0];
            // First compare, not through the subtraction, as Due might be an extreme long, which would wrap around.
            if (item.Due > now)
            {
                nextDue = item.Due;
                return null;
            }

            HeapRemoveAt(0);
            nextDue = 0;
            if (item is Reaction r)
            {
                r._timing = Timing.Unscheduled; // Reset at the start of the outermost run (semantics.md 16.9).
                return r;
            }
            if (item is WeakReaction wr)
            {
                r = wr.Reaction;
                if (r == null) continue;
                r._timing = Timing.Unscheduled; // Reset at the start of the outermost run (semantics.md 16.9).
                return r;
            }
            if (item is QueuedAction a)
                return a.Action;
            throw new InvalidOperationException("Inappropriate element in queue");
        }
        nextDue = long.MaxValue;
        return null;
    }

    /// <summary>
    /// Removes every queued item, so that queued reactions and actions are released.
    /// <see cref="FinishShutdown"/> calls it, under <c>lock (this)</c>, when the shutdown finishes.
    /// </summary>
    protected void QueueClear()
    {
        var heap = _heap;
        for (var i = 0; i < _heapCount; i++)
        {
            heap[i].HeapIndex = -1;
            heap[i] = null;
        }

        _heapCount = 0;
    }

    void HeapPush(QueuedItem item)
    {
        var count = _heapCount;
        var heap = _heap;
        if (heap == null || count == heap.Length)
        {
            var capacity = heap == null ? 4 : heap.Length * 2;
            var grown = new QueuedItem[capacity];
            if (count > 0)
                Array.Copy(heap!, grown, count);
            _heap = heap = grown;
        }

        heap[count] = item;
        item.HeapIndex = count;
        _heapCount = count + 1;
        SiftUp(count);
    }

    void HeapRemoveAt(int index)
    {
        var last = _heapCount - 1;
        var removed = _heap[index];
        removed.HeapIndex = -1;
        _heapCount = last;
        if (index == last)
        {
            _heap[last] = null;
            return;
        }

        var moved = _heap[last];
        _heap[last] = null;
        _heap[index] = moved;
        moved.HeapIndex = index;
        HeapFix(index);
    }

    // The key at index changed, or a leaf was moved there. Restore the heap property both ways.
    void HeapFix(int index)
    {
        if (index > 0 && _heap[index].CompareTo(_heap[(index - 1) >> 1]) < 0)
            SiftUp(index);
        else
            SiftDown(index);
    }

    void SiftUp(int index)
    {
        var heap = _heap;
        var item = heap[index];
        while (index > 0)
        {
            var parent = (index - 1) >> 1;
            var parentItem = heap[parent];
            if (parentItem.CompareTo(item) <= 0)
                break;
            heap[index] = parentItem;
            parentItem.HeapIndex = index;
            index = parent;
        }

        heap[index] = item;
        item.HeapIndex = index;
    }

    void SiftDown(int index)
    {
        var heap = _heap;
        var count = _heapCount;
        var item = heap[index];
        while (true)
        {
            var left = (index << 1) + 1;
            if (left >= count)
                break;
            var smallest = left;
            var right = left + 1;
            if (right < count && heap[right].CompareTo(heap[left]) < 0)
                smallest = right;
            if (item.CompareTo(heap[smallest]) <= 0)
                break;
            var child = heap[smallest];
            heap[index] = child;
            child.HeapIndex = index;
            index = smallest;
        }

        heap[index] = item;
        item.HeapIndex = index;
    }

    #endregion

    /// <summary>
    /// Creates the scheduler and installs it on the calling thread, which becomes the thread it owns.
    /// Call it from that thread.
    /// </summary>
    /// <remarks>
    /// The scheduler is announced to <see cref="Reactive"/>, so <see cref="Reactive.Shutdown"/> reaches it,
    /// and <see cref="Current"/> knows it.
    /// </remarks>
    /// <exception cref="ReactiveException">The calling thread already has a scheduler.</exception>
    protected Scheduler()
    {
        lock (StaticLock)
            // ReSharper disable once VirtualMemberCallInConstructor
            Install();
    }

    // Scheduler subclasses keep their own names in different places. Read them only when monitoring,
    // after construction has finished, so subclasses need no monitoring code.
    internal string MonitorName
    {
        get
        {
            try
            {
                for (var t = GetType(); t != null && t != typeof(Scheduler); t = t.BaseType)
                {
                    var candidate = t.GetProperty("Name",
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance |
                        System.Reflection.BindingFlags.DeclaredOnly);
                    if (candidate != null && candidate.PropertyType == typeof(string) && candidate.GetIndexParameters().Length == 0)
                    {
                        var name = candidate.GetValue(this, null) as string;
                        if (!string.IsNullOrEmpty(name))
                            return name;
                        break;
                    }
                }
            }
            catch
            {
                // A scheduler name is only a monitoring label.
            }
            return _thread?.Name;
        }
    }

    // Sets the scheduler of the calling thread and returns the previous one. For schedulers whose
    // items do not run on one fixed thread: set it around each item and restore it afterwards.
    // This should only be called when no reaction is loaded
    internal static Scheduler SwapCurrent(Scheduler next)
    {
        var previous = _tCurrent;
        _tCurrent = next;
        return previous;
    }

    /// <summary>
    /// The scheduler of the calling thread, or null when it has none.
    /// </summary>
    /// <remarks>
    /// <see cref="Reactor()"/> uses it. It stays set during a shutdown and is null once the shutdown has
    /// finished.
    /// </remarks>
    public static Scheduler Current => _tCurrent;
    
    /// <summary>
    /// The scheduler a reactor uses when it is given none, or null when there is none.
    /// </summary>
    /// <remarks>
    /// A reactor uses the scheduler passed to its constructor, or <see cref="Current"/> for the constructors
    /// without a scheduler. When that scheduler is null, the reactor uses <see cref="Default"/> instead, and
    /// throws <see cref="ReactiveException"/> only when both are null. The field starts as null. Set it when
    /// reactors are created where the thread has no scheduler of its own, for example in Blazor components.
    /// </remarks>
    public static Scheduler Default;
    
    /// <summary>
    /// True when the calling thread is running this scheduler's work, that is, when <see cref="Current"/> is
    /// this scheduler. Derived schedulers use it to decide between running work directly during shutdown and
    /// posting it to the loop.
    /// </summary>
    protected bool IsCurrentScheduler => _tCurrent == this;

    /// <summary>
    /// Runs an item taken from the queue with <see cref="Dequeue"/>, synchronously on the calling thread: a
    /// <see cref="Reaction"/> runs with its reads recorded, and an <see cref="System.Action"/> runs with its
    /// exception logged. This is the way for a scheduler to run its queued items.
    /// </summary>
    /// <remarks>
    /// Call it on the scheduler's own thread, outside <c>lock (this)</c>. It does nothing for null. An exception
    /// from the reaction or the action is logged.
    /// </remarks>
    /// <param name="obj">The reaction or action to run.</param>
    /// <exception cref="ReactiveException">Another reaction is running on this thread, which means the
    /// scheduler runs a nested message pump.</exception>
    protected void RunObject(object obj)
    {
        if (obj == null) return;
        if (obj is Reaction r)
        {
            var mStart = Reactive.Monitor;
            long startTicks = 0;
            if (mStart != null)
            {
                startTicks = Stopwatch.GetTimestamp();
                MonitorHooks.SchedulerTurnStarted(mStart, this, r);
            }
            try
            {
                r.Run();
            }
            finally
            {
                var mEnd = Reactive.Monitor;
                if (mEnd != null)
                {
                    var elapsed = startTicks != 0 ? Stopwatch.GetTimestamp() - startTicks : 0;
                    MonitorHooks.SchedulerTurnFinished(mEnd, this, r, elapsed);
                }
            }
        }
        else
            Reactive.SafeInvoke((Action)obj);
    }

    /// <summary>
    /// Queues <paramref name="action"/> like <see cref="Queue(Action)"/>, but the action does not run before
    /// <paramref name="delay"/> has passed.
    /// </summary>
    /// <remarks>
    /// The action is queued at once. An action still waiting for its delay when the shutdown begins does not
    /// run. The base <see cref="Scheduler"/> keeps the queue, so every scheduler, built-in or written by the user,
    /// honors the delay.
    /// </remarks>
    /// <param name="delay">How long the action waits, a positive time span.</param>
    /// <param name="action">The work to execute on the scheduler's thread.</param>
    public void Queue(TimeSpan delay, Action action)
    {
        if (action == null) return;
        var when = Later(delay);
        lock (this)
        {
            if (IsFinishing) return;
            HeapPush(new QueuedAction { Action = action, Due = when, Sequence = ++_nextSequence });
            OnQueueModified();
        }
    }

    /// <summary>
    /// Requests the shutdown of this scheduler and returns without waiting for it to finish. Use
    /// <see cref="Reactive.Shutdown"/> to shut down all schedulers and wait for them.
    /// </summary>
    /// <remarks>
    /// <para>It can be called from any thread, also from inside a reaction, paused or not. From the request on,
    /// queued reactions and queued actions no longer run, the item that is running at that moment finishes,
    /// and new work and new reactors are refused silently. A reaction that calls it is the last one this
    /// scheduler runs. A second call starts nothing new. Work that must happen is done before the request, for
    /// example with <see cref="Run(System.Action)"/>.</para>
    /// <para>The shutdown has finished when the reactors that are still alive have been disposed and the
    /// scheduler has been removed from its thread, so <see cref="Current"/> is null there. The cleanup happens
    /// on the scheduler's own thread, once the item that is running has returned. A scheduler created by
    /// <c>CreateNew</c> then ends its loop; one attached to an existing loop leaves that loop running.</para>
    /// </remarks>
    public void Shutdown()
    {
        lock (this)
        {
            if (_finishing) return;
            _finishing = true;
            InitiateShutdown();
        }
        var m = Reactive.Monitor;
        if (m != null)
            MonitorHooks.SchedulerShutdown(m, this, false);
    }

    /// <summary>
    /// Starts the shutdown of this scheduler by waking or posting its loop, so that
    /// <see cref="FinishShutdown"/> runs on the scheduler's own thread once the item that is running
    /// has returned.
    /// </summary>
    /// <remarks>
    /// <see cref="Shutdown"/> calls it once, for the first request, under <c>lock (this)</c>. It can run on
    /// any thread, not necessarily the scheduler's own, and while the lock is held, so it only signals or
    /// posts and never waits. A scheduler whose loop is waiting uses <see cref="IsCurrentScheduler"/> to
    /// tell whether the request came from inside one of its own items, which sees the request when it
    /// returns.
    /// </remarks>
    // Called when the shutdown should wake up whatever loop is waiting for a shutdown message
    // Called only once, not necessarily on the scheduler its thread, but this will be locked
    protected abstract void InitiateShutdown();

    internal static Scheduler[] SnapshotAll()
    {
        lock (StaticLock)
            return [.. All];
    }

    internal virtual void WaitUntilFinished()
    {
        // If we are the owner thread then every shutdown has already processed the shutdown request and we are either outside
        // the message handling, in which case the shutdown was done, or we are inside the message handling and this is 
        // the last executing message. So if we are the owner thread we are done in any case
        if (IsCurrentScheduler) return;
        _finished.Wait();
    }

    internal bool TryAddReactor(Reactor reactor)
    {
        lock (this)
        {
            if (_finishing)
                return false;
            var handle = reactor.WeakHandle;
            if (handle == null)
            {
                _reactors.Add(reactor);
                return true;
            }

            List<WeakReference<Reactor>> dead = null;
            if (_weakReactors.Count >= _weakPruneAt)
            {
                var m = Reactive.Monitor;
                if (m != null)
                {
                    foreach (var w in _weakReactors)
                    {
                        if (!w.TryGetTarget(out _))
                            (dead ??= []).Add(w);
                    }
                    if (dead != null)
                    {
                        foreach (var w in dead)
                            _weakReactors.Remove(w);
                    }
                }
                else
                {
                    _weakReactors.RemoveWhere(w => !w.TryGetTarget(out _));
                }
                _weakPruneAt = Math.Max(MinWeakPrune, _weakReactors.Count * 2);
            }

            _weakReactors.Add(handle);
            if (dead != null)
            {
                var m = Reactive.Monitor;
                if (m != null)
                {
                    foreach (var w in dead)
                        MonitorHooks.WeakReactorCollected(m, w, this);
                }
            }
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
    /// It calls <see cref="Queue(TimeSpan, Action)"/> with no delay.
    /// </summary>
    /// <remarks>
    /// Never run the action inline, and never block. A reaction queues its runs through
    /// this method. Work that arrives after the shutdown began is dropped, and queued items no longer run
    /// once it has begun.
    /// </remarks>
    /// <param name="action">The work to execute on the scheduler's thread.</param>
    public void Queue(Action action)
        => Queue(TimeSpan.Zero, action);

    bool _completing;

    /// <summary>
    /// Finishes the shutdown: disposes the reactors of this scheduler that are still alive, removes the
    /// scheduler from its thread and releases everything that waits for the end, such as
    /// <see cref="Reactive.Shutdown"/> and a <see cref="Run(System.Action)"/> whose action never ran.
    /// A derived scheduler calls it on its own thread, after the item that was running has returned.
    /// </summary>
    protected virtual void FinishShutdown()
    {
        try
        {
            lock (this)
            {
                if (_completing) return;
                _completing = true;
                _finishing = true;
                QueueClear();
            }

            DisposeAllReactors();
            lock (StaticLock)
                Uninstall();
            var m = Reactive.Monitor;
            try
            {
                if (m != null)
                    MonitorHooks.SchedulerShutdown(m, this, true);
            }
            finally
            {
                _finished.Set();
            }
        }
        catch (Exception e)
        {
            Reactive.OnUnhandledException(e);
        }
    }

    /// <summary>
    /// Checks the name that <c>CreateNew</c> of a scheduler gets. Derived schedulers call it before they create a thread.
    /// </summary>
    /// <param name="name">The thread name to check.</param>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null or empty.</exception>
    internal static void ValidateSchedulerName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("name cannot be empty", nameof(name));
    }

    static ReactiveException AlreadyHas(Type existing)
        => new($"This thread already has a scheduler of type {existing}");

    /// <summary>
    /// Called under static lock
    /// </summary>
    protected virtual void Install()
    {
        _thread = Thread.CurrentThread;
        var current = _tCurrent;
        if (current!=null)
            throw AlreadyHas(current.GetType());
        _tCurrent = this;
        All.Add(this);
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

    /// <summary>
    /// Called under static lock
    /// </summary>
    protected virtual void Uninstall()
    {
        if (_tCurrent == this)
            _tCurrent = null;
        All.Remove(this);
    }

    #region Synchronous fuckery

    /// <summary>
    /// Runs <paramref name="action"/> on this scheduler and returns when it has run.
    /// </summary>
    /// <remarks>
    /// Called on the thread of the scheduler itself, it runs the action inline. From any other thread it
    /// queues the action, in order with the other queued work, and waits for it. The action is not a
    /// reaction and records no reads. An exception that the action throws is thrown again in the caller and
    /// is not logged.
    /// </remarks>
    /// <param name="action">The work to run. Null does nothing.</param>
    /// <exception cref="ReactiveException">The scheduler finished before the action ran.</exception>
    /// <example>
    /// <code>
    /// io.Run(() =&gt; File.WriteAllText(path, text.Value));   // returns when the file is written
    /// io.Shutdown();
    /// </code>
    /// </example>
    public void Run(Action action)
    {
        if (this == Current)
            action?.Invoke();
        else
            RunElsewhere(action);
    }

    private void RunElsewhere(Action action)
    {
        Exception error = null;
        // We wrap it ourselves so we can pass an exception back to the called if it were to occur
        if (action != null)
        {
            using var ready = new ManualResetEventSlim(false);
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
                    // ReSharper disable once AccessToDisposedClosure
                    ready.Set();
                }
            });
            WaitOrDie(ready);
        }

        if (error != null)
            ExceptionDispatchInfo.Capture(error).Throw();
    }

    // Waits until the queued item has run, or until the shutdown has finished. FinishShutdown always runs after the
    // item that is running at that moment, so once _finished is set nothing can still set ready.
    private void WaitOrDie(ManualResetEventSlim ready)
    {
        WaitHandle.WaitAny([ready.WaitHandle, _finished.WaitHandle]);
        if (!ready.IsSet)
            throw new ReactiveException("The scheduler shut down before the action ran");
    }

    /// <summary>
    /// Runs <paramref name="action"/> on this scheduler, returns when it has run, and gives back its result.
    /// </summary>
    /// <remarks>
    /// It follows <see cref="Run(System.Action)"/>: inline on the thread of the scheduler, queued and awaited from
    /// any other thread. An exception that the function throws is thrown again in the caller and is not logged.
    /// </remarks>
    /// <typeparam name="T">The type of the result.</typeparam>
    /// <param name="action">The function to run. Null returns <c>default(T)</c>.</param>
    /// <returns>What <paramref name="action"/> returned.</returns>
    /// <exception cref="ReactiveException">The scheduler finished before the function ran.</exception>
    /// <example>
    /// <code>
    /// var person = wpf.Run(() =&gt; new Person());   // created on the dispatcher thread
    /// </code>
    /// </example>
    public T Run<T>(Func<T> action)
        => action == null ? default(T) : Current == this ? action() : RunElsewhere(action);

    private T RunElsewhere<T>(Func<T> action)
    {
        // We wrap it ourselves so we can pass an exception back to the called if it were to occur
        T result = default;
        Exception error = null;

        using var ready = new ManualResetEventSlim(false);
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
                // ReSharper disable once AccessToDisposedClosure
                ready.Set();
            }
        });
        WaitOrDie(ready);
        if (error != null)
            ExceptionDispatchInfo.Capture(error).Throw();
        return result;
    }

    #endregion

    #region Even more synchronous fuckery

    private readonly HashSet<Reaction> _outerReactions = [];

    /// <summary>
    /// Runs <paramref name="reaction"/> inline on the calling thread, the scheduler's part of
    /// <see cref="Reaction.Execute()"/>. A derived scheduler can override it to add its own checks.
    /// </summary>
    /// <remarks>
    /// It does nothing once the shutdown has begun. It throws <see cref="ReactiveException"/> when this
    /// scheduler is not <see cref="Current"/> on the calling thread, and when another reaction is recording
    /// there. Otherwise it runs the reaction with its reads recorded and logs an exception from it.
    /// </remarks>
    /// <param name="reaction">The reaction to run.</param>
    protected internal virtual void Execute(Reaction reaction)
    {
        if (IsFinishing)
            return;
        if (!IsCurrentScheduler)
            throw new ReactiveException("Execute can only be performed on the correct thread");
        if (Reaction.IsRecording)
            throw new ReactiveException("Cannot execute a reaction when another one is running");
        var beforeR = CurrentReaction;
        var added = beforeR != null && _outerReactions.Add(beforeR);
        var beforeP = Recording;
        try
        {
            var alreadyRunningInOuterScope = _outerReactions.Contains(reaction);
            var m = Reactive.Monitor;
            if (m != null)
                MonitorHooks.ReactionExecuted(m, reaction, alreadyRunningInOuterScope);
            if (!alreadyRunningInOuterScope)
            {
                using (MonitorHooks.BeginQueueCause(MonitorQueueCause.Execute))
                    Requeue(reaction, TimingChange.Unschedule);
            }

            reaction.NestedRun(alreadyRunningInOuterScope);
        }
        finally
        {
            CurrentReaction = beforeR;
            Recording = beforeP;
            if (added) _outerReactions.Remove(beforeR);
        }
    }

    #endregion

    #region Timing

    // A fake clock used during testing
    internal static Func<long> TestNow;
#if NET48
    [DllImport("kernel32.dll")]
    static extern ulong GetTickCount64();

    /// <summary>
    /// The current time in milliseconds, as <c>Environment.TickCount64</c> reports it
    /// (<c>GetTickCount64</c> from <c>kernel32.dll</c> on .NET Framework). Timed runs measure their delays against it.
    /// </summary>
    public static long Now => TestNow?.Invoke() ?? unchecked((long)GetTickCount64());
#else
    /// <summary>
    /// The current time in milliseconds, as <c>Environment.TickCount64</c> reports it.
    /// Timed runs measure their delays against it.
    /// </summary>
    public static long Now => TestNow?.Invoke() ?? Environment.TickCount64;
#endif

    internal static long Later(TimeSpan ts) => Later(Now, ts);

    internal static long Later(long now, TimeSpan ts) => (long)(now + ts.TotalMilliseconds);

    #endregion
    
}