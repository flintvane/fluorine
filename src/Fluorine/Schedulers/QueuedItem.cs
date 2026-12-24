using System;

namespace Fluorine;

/// <summary>
/// An item in the queue of a <see cref="Scheduler"/>. <see cref="Reaction"/> derives from it, as does the
/// internal item that holds an action queued with <see cref="Scheduler.Queue(System.Action)"/> or
/// <see cref="Scheduler.Queue(System.TimeSpan, System.Action)"/>.
/// </summary>
/// <remarks>
/// The scheduler keeps its items ordered by due time, and items with the same due time in the order in which
/// they were queued. A derived scheduler takes items from the queue through <see cref="Scheduler.Dequeue"/>.
/// </remarks>
public class QueuedItem : IComparable<QueuedItem>
{
    internal long Due;
    internal long Sequence;

    // Slot in the scheduler's heap, or -1 when this item is not queued. The heap clears the
    // slot and sets this back to -1 on remove, so a finished item is not retained by the array.
    internal int HeapIndex = -1;

    internal void CopyFrom(QueuedItem from)
    {
        Due=from.Due;
        Sequence=from.Sequence;
    }

    /// <summary>
    /// Compares this item with <paramref name="other"/> by due time, and items with the same due time by the
    /// order in which they were queued.
    /// </summary>
    /// <param name="other">The item to compare with. Null comes after this item.</param>
    /// <returns>A negative number when this item comes first, zero when both are the same item, and a positive
    /// number when <paramref name="other"/> comes first.</returns>
    public int CompareTo(QueuedItem other)
    {
        if (ReferenceEquals(this, other)) return 0;
        if (other is null) return 1;
        var dueComparison = Due.CompareTo(other.Due);
        if (dueComparison != 0) return dueComparison;
        return Sequence.CompareTo(other.Sequence);
    }
}