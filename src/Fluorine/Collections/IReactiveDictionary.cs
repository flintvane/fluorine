using System.Collections.Generic;

namespace Fluorine
{
    /// <summary>
    /// A reactive dictionary: <see cref="ReactiveDictionary{TKey,TValue}"/> without order,
    /// <see cref="ReactiveSortedDictionary{TKey,TValue}"/> in key comparer order.
    /// </summary>
    public interface IReactiveDictionary<TKey, TValue> : IEnumerable<KeyValuePair<TKey, TValue>>
    {
        IReactiveDictionaryVersion<TKey, TValue> Entries { get; }
        int Count { get; }
        TValue this[TKey key] { get; set; }
        IEnumerable<TKey> Keys { get; }
        IEnumerable<TValue> Values { get; }
        bool ContainsKey(TKey key);
        bool TryGetValue(TKey key, out TValue value);
        bool Add(TKey key, TValue value);
        bool SetValue(TKey key, TValue value);
        bool SetValue(TKey key, TValue value, out TValue oldValue);
        bool Remove(TKey key);
        void Clear();
        bool Apply(IEnumerable<DictChange<TKey, TValue>> changes);
    }

    /// <summary>
    /// One published picture of an <see cref="IReactiveDictionary{TKey,TValue}"/>.
    /// Diff compares it with an earlier picture of the same dictionary.
    /// </summary>
    public interface IReactiveDictionaryVersion<TKey, TValue> : IReadOnlyDictionary<TKey, TValue>
    {
        DictChange<TKey, TValue>[] Diff(IReactiveDictionaryVersion<TKey, TValue> previous);
    }
}
