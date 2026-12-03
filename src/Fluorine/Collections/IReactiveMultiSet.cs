using System.Collections.Generic;

namespace Fluorine
{
    /// <summary>
    /// One published picture of a <see cref="ReactiveMultiSet{TKey,TValue}"/>.
    /// Diff compares it with an earlier picture of the same multiset, pair by pair.
    /// </summary>
    public interface IReactiveMultiSetVersion<TKey, TValue> : IEnumerable<KeyValuePair<TKey, TValue>>
    {
        /// <summary>The number of pairs.</summary>
        int Count { get; }

        /// <summary>The number of keys.</summary>
        int KeyCount { get; }

        IEnumerable<TKey> Keys { get; }
        bool ContainsKey(TKey key);
        bool Contains(TKey key, TValue value);
        bool TryGetValues(TKey key, out IReactiveSetVersion<TValue> values);
        MultiSetChange<TKey, TValue>[] Diff(IReactiveMultiSetVersion<TKey, TValue> previous);
    }
}
