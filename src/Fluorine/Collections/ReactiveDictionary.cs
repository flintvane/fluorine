using System.Collections;
using System.Collections.Generic;

namespace Fluorine
{
    /// <summary>
    /// A reactive dictionary: <see cref="ReactiveHashedDictionary{TKey,TValue}"/> without order,
    /// <see cref="ReactiveSortedDictionary{TKey,TValue}"/> in key comparer order.
    /// </summary>
    public abstract class ReactiveDictionary<TKey, TValue> : Register, IEnumerable<KeyValuePair<TKey, TValue>>
    {
        public abstract ReactiveDictionaryVersion<TKey, TValue> Entries { get; }
        public abstract int Count { get; }
        public abstract TValue this[TKey key] { get; set; }
        public abstract IEnumerable<TKey> Keys { get; }
        public abstract IEnumerable<TValue> Values { get; }
        public abstract bool ContainsKey(TKey key);
        public abstract bool TryGetValue(TKey key, out TValue value);
        public abstract bool Add(TKey key, TValue value);
        public abstract bool SetValue(TKey key, TValue value);
        public abstract bool SetValue(TKey key, TValue value, out TValue oldValue);
        public abstract bool Remove(TKey key);
        public abstract void Clear();
        public abstract bool Apply(IEnumerable<DictChange<TKey, TValue>> changes);
        public abstract IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        
        public static ReactiveDictionary<TKey, TValue> Create<TKey, TValue>(IEqualityComparer<TKey> comparer) => new ReactiveHashedDictionary<TKey, TValue>(comparer);
        public static ReactiveDictionary<TKey, TValue> Create<TKey, TValue>(IComparer<TKey> comparer) => new ReactiveSortedDictionary<TKey, TValue>(comparer);

        public static ReactiveDictionary<TKey, TValue> Create<TKey, TValue>(bool preferSorting = false)
            => preferSorting && TypeHelpers.IsComparable(typeof(TKey)) 
                ? new ReactiveSortedDictionary<TKey, TValue>() 
                : new ReactiveHashedDictionary<TKey, TValue>();
    }

    /// <summary>
    /// One published picture of an <see cref="ReactiveDictionary{TKey,TValue}"/>.
    /// Diff compares it with an earlier picture of the same dictionary.
    /// </summary>
    public abstract class ReactiveDictionaryVersion<TKey, TValue> : IReadOnlyDictionary<TKey, TValue>
    {
        public abstract DictChange<TKey, TValue>[] Diff(ReactiveDictionaryVersion<TKey, TValue> previous);
        public abstract IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public abstract int Count { get; }
        public abstract bool ContainsKey(TKey key);
        public abstract bool TryGetValue(TKey key, out TValue value);
        public abstract TValue this[TKey key] { get; }
        public abstract IEnumerable<TKey> Keys { get; }
        public abstract IEnumerable<TValue> Values { get; }
    }
    
    public readonly struct DictChange<TKey,TValue>(ChangeKind kind, TKey key, TValue value, TValue previousValue)
    {
        public ChangeKind Kind { get; } = kind;
        public TKey Key { get; } = key;
        public TValue Value { get; } = value;
        public TValue PreviousValue { get; } = previousValue;
    }
}
