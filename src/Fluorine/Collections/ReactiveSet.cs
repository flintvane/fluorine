using System;
using System.Collections;
using System.Collections.Generic;

namespace Fluorine
{
    /// <summary>
    /// One published picture of an <see cref="ReactiveSet{T}"/>.
    /// Diff compares it with an earlier picture of the same kind of set.
    /// </summary>
    public abstract class ReactiveSetVersion<T>: IReadOnlyCollection<T>
    {
        public abstract bool Contains(T item);
        public abstract SetChange<T>[] Diff(ReactiveSetVersion<T> previous);
        public abstract int Count { get; }
        public abstract IEnumerator<T> GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
    
    /// <summary>
    /// A reactive set: <see cref="ReactiveHashedSet{T}"/> without order,
    /// <see cref="ReactiveSortedSet{T}"/> in comparer order.
    /// </summary>
    public abstract class ReactiveSet<T> : Register,  IEnumerable<T>
    {
        public abstract ReactiveSetVersion<T> Values { get; }
        public abstract int Count { get; }
        public abstract bool Contains(T item);
        public abstract bool Add(T item);
        public abstract bool Remove(T item);
        public abstract void Clear();
        public abstract bool Set(IEnumerable<T> items);
        public abstract bool Apply(IEnumerable<SetChange<T>> changes);

        public abstract IEnumerator<T> GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public static ReactiveSet<T> Create(IEqualityComparer<T> comparer) => new ReactiveHashedSet<T>(comparer);
        public static ReactiveSet<T> Create(IComparer<T> comparer) => new ReactiveSortedSet<T>(comparer);

        public static ReactiveSet<T> Create(bool preferSorting=false) 
            => preferSorting && IsComparable(typeof(T)) 
                ? new ReactiveSortedSet<T>() 
                : new ReactiveHashedSet<T>();

        public static bool IsComparable(Type type)
        {
            if (type is null) return false;

            // Preferred generic interface
            if (typeof(IComparable<>).MakeGenericType(type).IsAssignableFrom(type)) return true;

            // Non-generic fallback
            if (typeof(IComparable).IsAssignableFrom(type)) return true;

            // Enums are comparable
            if (type.IsEnum) return true;

            // Nullable<T>
            var underlying = Nullable.GetUnderlyingType(type);
            return underlying != null && IsComparable(underlying);
        }
    }
}