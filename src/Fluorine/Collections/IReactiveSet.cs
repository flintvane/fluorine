using System.Collections.Generic;

namespace Fluorine
{
    /// <summary>
    /// A reactive set: <see cref="ReactiveSet{T}"/> without order,
    /// <see cref="ReactiveSortedSet{T}"/> in comparer order.
    /// </summary>
    public interface IReactiveSet<T> : IEnumerable<T>
    {
        IReactiveSetVersion<T> Values { get; }
        int Count { get; }
        bool Contains(T item);
        bool Add(T item);
        bool Remove(T item);
        void Clear();
        bool Set(IEnumerable<T> items);
        bool Apply(IEnumerable<SetChange<T>> changes);
    }

    /// <summary>
    /// One published picture of an <see cref="IReactiveSet{T}"/>.
    /// Diff compares it with an earlier picture of the same kind of set.
    /// </summary>
    public interface IReactiveSetVersion<T> : IReadOnlyCollection<T>
    {
        bool Contains(T item);
        SetChange<T>[] Diff(IReactiveSetVersion<T> previous);
    }
}
