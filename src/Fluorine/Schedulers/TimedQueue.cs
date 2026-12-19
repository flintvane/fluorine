using System;
using System.Collections.Generic;

namespace Fluorine;

/// <summary>
/// Priority queue of scheduled reactions and actions, ordered by due time and then by arrival
/// (unique sequence number). Not thread-safe on its own: the owning scheduler must guard every
/// call with its own lock (<c>lock (this)</c>).
/// </summary>
internal sealed class TimedQueue
{
    readonly SortedSet<TimedItem> _items = new(TimedItemComparer.Instance);
    readonly Dictionary<Reaction, TimedItem> _queued = new();
    // Reactions taken from _items whose run has not started yet. A trigger or suspension that arrives
    // in that window only changes the timing; TryStartRun decides what happens with it.
    readonly Dictionary<Reaction, TimedItem> _starting = new();
    long _nextSequence;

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

    public bool IsEmpty => _items.Count == 0;

    public bool TryPeekDue(out long due)
    {
        if (_items.Count == 0)
        {
            due = 0;
            return false;
        }
        due = _items.Min.Due;
        return true;
    }

    public void AddAction(Action action, long due)
    {
        _items.Add(new TimedItem { Action = action, Due = due, Sequence = ++_nextSequence });
    }

    /// <summary>
    /// Applies <paramref name="change"/> to <paramref name="reaction"/> and updates its position
    /// in the queue. Returns false if the change was ignored (e.g. a merge change on a disposing reaction).
    /// </summary>
    public bool ModifyQueuePos(Reaction reaction, TimingChange change)
    {
        // Once Dispose() clears _lambda, Disposing stays true forever. Merge changes come from
        // Trigger and Suspend: ignoring them here guarantees they can neither postpone a pending
        // detaching run nor re-queue a reaction that has already detached. Non-merge changes
        // (Immediate from Dispose itself, and Unschedule from Run/Execute) still have to go through.
        if (reaction.Disposing && change.Merge)
            return false;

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

        return true;
    }

    public bool TryStartRun(Reaction reaction, long now)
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

    /// <summary>
    /// Removes and returns the earliest item if its due time is at or before <paramref name="now"/>.
    /// If the queue is non-empty but the earliest item is still in the future, sets <paramref name="nextDue"/>
    /// to its due time and returns false.
    /// </summary>
    public bool TryDequeueDue(long now, out Reaction reaction, out Action action, out long nextDue)
    {
        if (_items.Count == 0)
        {
            reaction = null;
            action = null;
            nextDue = long.MaxValue;
            return false;
        }

        TimedItem item = _items.Min;
        // First compare, not through the subtraction, as Due might be an extreme long, which would wrap around.
        if (item.Due > now)
        {
            reaction = null;
            action = null;
            nextDue = item.Due;
            return false;
        }

        _items.Remove(item);
        if (item.Reaction != null)
        {
            _queued.Remove(item.Reaction);
            _starting[item.Reaction] = item;
            reaction = item.Reaction;
            action = null;
        }
        else
        {
            reaction = null;
            action = item.Action;
        }
        nextDue = 0;
        return true;
    }

    public void Clear()
    {
        _items.Clear();
        _queued.Clear();
        _starting.Clear();
    }
}
