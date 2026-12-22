using System;

namespace Fluorine;

public class QueuedItem : IComparable<QueuedItem>
{
    internal long Due;
    internal long Sequence;

    public int CompareTo(QueuedItem other)
    {
        if (ReferenceEquals(this, other)) return 0;
        if (other is null) return 1;
        var dueComparison = Due.CompareTo(other.Due);
        if (dueComparison != 0) return dueComparison;
        return Sequence.CompareTo(other.Sequence);
    }
}