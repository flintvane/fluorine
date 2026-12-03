using System;
using System.Collections;
using System.Collections.Generic;

namespace Fluorine
{
    /// <summary>
    /// A dictionary of sets, published as the dictionary's own pictures.
    /// Each key holds an <see cref="IReactiveSetVersion{T}"/>.
    /// <see cref="Entries"/> is that dictionary picture: compare two with
    /// <see cref="IReactiveDictionaryVersion{TKey,TValue}.Diff"/>.
    /// For an <see cref="ChangeKind.Updated"/> key, the new group and the previous
    /// group share this multiset as their owner, so the group
    /// <see cref="IReactiveSetVersion{T}.Diff"/> is the pair change.
    /// <see cref="ContainsKey"/> subscribes to that key's presence.
    /// <see cref="TryGetValues"/> and <see cref="Contains"/> subscribe to that key's group.
    /// <see cref="Count"/> is the number of pairs. <see cref="KeyCount"/> is the number of keys.
    /// Hash keys and hash values use <see cref="IEqualityComparer{T}"/>.
    /// Sorted keys and sorted values use <see cref="IComparer{T}"/>.
    /// A hash must stay stable while that key or value is present.
    /// A sorted comparison must stay stable in the same way. A null key is rejected.
    /// An equal value already stored under that key is left in place.
    /// </summary>
    public sealed class ReactiveMultiSet<TKey, TValue> : IEnumerable<KeyValuePair<TKey, TValue>>
    {
        static readonly bool KeyCanBeNull = default(TKey) == null;

        readonly bool _keysSorted;
        readonly bool _valuesSorted;
        readonly IEqualityComparer<TKey> _keyEquality;
        readonly IComparer<TKey> _keyOrder;
        readonly IEqualityComparer<TValue> _valueEquality;
        readonly IComparer<TValue> _valueOrder;
        readonly IReactiveSetVersion<TValue> _empty;
        readonly IReactiveDictionary<TKey, IReactiveSetVersion<TValue>> _map;
        readonly object _gate = new object();
        int _count;
        int _depth;

        public ReactiveMultiSet(
            bool keysSorted = false,
            bool valuesSorted = false,
            IEqualityComparer<TKey> keyEquality = null,
            IComparer<TKey> keyOrder = null,
            IEqualityComparer<TValue> valueEquality = null,
            IComparer<TValue> valueOrder = null)
            : this(null, keysSorted, valuesSorted, keyEquality, keyOrder, valueEquality, valueOrder, false)
        {
        }

        public ReactiveMultiSet(
            IEnumerable<KeyValuePair<TKey, TValue>> items,
            bool keysSorted = false,
            bool valuesSorted = false,
            IEqualityComparer<TKey> keyEquality = null,
            IComparer<TKey> keyOrder = null,
            IEqualityComparer<TValue> valueEquality = null,
            IComparer<TValue> valueOrder = null)
            : this(items, keysSorted, valuesSorted, keyEquality, keyOrder, valueEquality, valueOrder, true)
        {
        }

        ReactiveMultiSet(
            IEnumerable<KeyValuePair<TKey, TValue>> items,
            bool keysSorted,
            bool valuesSorted,
            IEqualityComparer<TKey> keyEquality,
            IComparer<TKey> keyOrder,
            IEqualityComparer<TValue> valueEquality,
            IComparer<TValue> valueOrder,
            bool seeded)
        {
            if (seeded && items == null)
                throw new ArgumentNullException(nameof(items));
            _keysSorted = keysSorted;
            _valuesSorted = valuesSorted;
            _keyEquality = keyEquality ?? EqualityComparer<TKey>.Default;
            _keyOrder = keyOrder ?? Comparer<TKey>.Default;
            _valueEquality = valueEquality ?? EqualityComparer<TValue>.Default;
            _valueOrder = valueOrder ?? Comparer<TValue>.Default;
            if (valuesSorted)
                _empty = ReactiveSortedSet<TValue>.Version.CreateEmpty(_valueOrder, this);
            else
                _empty = ReactiveSet<TValue>.Version.CreateEmpty(_valueEquality, this);

            List<KeyValuePair<TKey, IReactiveSetVersion<TValue>>> seed = null;
            if (items != null)
            {
                var grouped = Group(items);
                seed = new List<KeyValuePair<TKey, IReactiveSetVersion<TValue>>>();
                foreach (var entry in grouped.Entries)
                {
                    seed.Add(new KeyValuePair<TKey, IReactiveSetVersion<TValue>>(entry.Key, entry.Value));
                    _count += entry.Value.Count;
                }
            }

            _map = CreateMap(seed);
        }

        public bool KeysSorted => _keysSorted;

        public bool ValuesSorted => _valuesSorted;

        /// <summary>The number of key/value pairs. A whole-multiset read.</summary>
        public int Count
        {
            get
            {
                lock (_gate)
                {
                    var count = _count;
                    var _ = _map.Count;
                    return count;
                }
            }
        }

        /// <summary>The number of keys. A whole-multiset read.</summary>
        public int KeyCount => _map.Count;

        /// <summary>
        /// The current dictionary picture. A whole-multiset read.
        /// The same published picture is the same instance.
        /// </summary>
        public IReactiveDictionaryVersion<TKey, IReactiveSetVersion<TValue>> Entries => _map.Entries;

        /// <summary>The keys of <see cref="Entries"/>, in key order when <see cref="KeysSorted"/> is set.</summary>
        public IEnumerable<TKey> Keys => Entries.Keys;

        public bool ContainsKey(TKey key)
        {
            RequireKey(key);
            return _map.ContainsKey(key);
        }

        public bool TryGetValues(TKey key, out IReactiveSetVersion<TValue> values)
        {
            RequireKey(key);
            return _map.TryGetValue(key, out values);
        }

        public bool Contains(TKey key, TValue value)
        {
            RequireKey(key);
            if (!_map.TryGetValue(key, out var group))
                return false;
            return group.Contains(value);
        }

        public bool Add(TKey key, TValue value)
        {
            RequireKey(key);
            return Mutate(() =>
            {
                if (!TryPeek(key, out var group))
                {
                    _count++;
                    _map.Add(key, AddValue(_empty, value));
                    return true;
                }

                var next = AddValue(group, value);
                if (ReferenceEquals(next, group))
                    return false;
                _count++;
                _map.SetValue(key, next);
                return true;
            });
        }

        public bool Remove(TKey key)
        {
            RequireKey(key);
            return Mutate(() =>
            {
                if (!TryPeek(key, out var group))
                    return false;
                _count -= group.Count;
                _map.Remove(key);
                return true;
            });
        }

        public bool Remove(TKey key, TValue value)
        {
            RequireKey(key);
            return Mutate(() =>
            {
                if (!TryPeek(key, out var group))
                    return false;
                var next = RemoveValue(group, value);
                if (ReferenceEquals(next, group))
                    return false;
                _count--;
                if (next.Count == 0)
                    _map.Remove(key);
                else
                    _map.SetValue(key, next);
                return true;
            });
        }

        public void Clear()
        {
            Mutate(() =>
            {
                _count = 0;
                _map.Clear();
                return true;
            });
        }

        /// <summary>
        /// Makes the pairs equal to <paramref name="items"/>, keeping the stored
        /// instance of a value already present under its key. Publishes one picture
        /// when the contents change, and records no read.
        /// </summary>
        public bool Set(IEnumerable<KeyValuePair<TKey, TValue>> items)
        {
            if (items == null)
                throw new ArgumentNullException(nameof(items));
            var incoming = Group(items);
            return Mutate(() =>
            {
                var current = Copy();
                var final = NewMap();
                foreach (var entry in current.Entries)
                {
                    if (!incoming.TryGetValue(entry.Key, out var desired))
                        continue;
                    incoming.Remove(entry.Key);
                    final.Set(entry.Key, Align(entry.Value, desired));
                }

                foreach (var entry in incoming.Entries)
                    final.Set(entry.Key, entry.Value);
                return Publish(current, final);
            });
        }

        /// <summary>
        /// Replays a dictionary <see cref="IReactiveDictionaryVersion{TKey,TValue}.Diff"/>
        /// as one picture. <see cref="ChangeKind.Removed"/> runs first, then
        /// <see cref="ChangeKind.Added"/>, then <see cref="ChangeKind.Updated"/>.
        /// Groups are rebuilt with this multiset's comparisons.
        /// A step that does not fit throws <see cref="ReactiveException"/> and leaves
        /// the multiset unchanged. Records no read.
        /// </summary>
        public bool Apply(IEnumerable<DictChange<TKey, IReactiveSetVersion<TValue>>> changes)
        {
            if (changes == null)
                throw new ArgumentNullException(nameof(changes));
            var recipe = new List<DictChange<TKey, IReactiveSetVersion<TValue>>>(changes);
            foreach (var change in recipe)
                RequireKey(change.Key);

            return Mutate(() =>
            {
                var current = Copy();
                var final = current.Branch();
                ApplyRecipe(final, recipe);
                return Publish(current, final);
            });
        }

        public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator()
        {
            foreach (var entry in Entries)
            {
                foreach (var value in entry.Value)
                    yield return new KeyValuePair<TKey, TValue>(entry.Key, value);
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        IReactiveDictionary<TKey, IReactiveSetVersion<TValue>> CreateMap(
            List<KeyValuePair<TKey, IReactiveSetVersion<TValue>>> seed)
        {
            if (_keysSorted)
            {
                if (seed == null)
                    return new ReactiveSortedDictionary<TKey, IReactiveSetVersion<TValue>>(_keyOrder);
                return new ReactiveSortedDictionary<TKey, IReactiveSetVersion<TValue>>(seed, _keyOrder);
            }

            if (seed == null)
                return new ReactiveDictionary<TKey, IReactiveSetVersion<TValue>>(_keyEquality);
            return new ReactiveDictionary<TKey, IReactiveSetVersion<TValue>>(seed, _keyEquality);
        }

        T Mutate<T>(Func<T> body)
        {
            lock (_gate)
            {
                var outer = _depth == 0;
                _depth++;
                try
                {
                    return body();
                }
                finally
                {
                    _depth--;
                    if (outer)
                        _count = SumPairs();
                }
            }
        }

        int SumPairs()
        {
            using (Reaction.Pause())
            {
                var total = 0;
                foreach (var entry in _map.Entries)
                    total += entry.Value.Count;
                return total;
            }
        }

        bool TryPeek(TKey key, out IReactiveSetVersion<TValue> group)
        {
            using (Reaction.Pause())
                return _map.TryGetValue(key, out group);
        }

        bool Publish(KeyMap current, KeyMap final)
        {
            var changes = DiffMaps(current, final);
            if (changes.Count == 0)
                return false;
            var total = 0;
            foreach (var entry in final.Entries)
                total += entry.Value.Count;
            _count = total;
            _map.Apply(changes);
            return true;
        }

        List<DictChange<TKey, IReactiveSetVersion<TValue>>> DiffMaps(KeyMap current, KeyMap final)
        {
            var changes = new List<DictChange<TKey, IReactiveSetVersion<TValue>>>();
            foreach (var entry in current.Entries)
            {
                if (!final.TryGetValue(entry.Key, out var next))
                    changes.Add(new DictChange<TKey, IReactiveSetVersion<TValue>>(
                        ChangeKind.Removed, entry.Key, entry.Value, default));
                else if (!ReferenceEquals(next, entry.Value))
                    changes.Add(new DictChange<TKey, IReactiveSetVersion<TValue>>(
                        ChangeKind.Updated, entry.Key, next, entry.Value));
            }

            foreach (var entry in final.Entries)
            {
                if (!current.Contains(entry.Key))
                    changes.Add(new DictChange<TKey, IReactiveSetVersion<TValue>>(
                        ChangeKind.Added, entry.Key, entry.Value, default));
            }

            return changes;
        }

        void ApplyRecipe(KeyMap final, List<DictChange<TKey, IReactiveSetVersion<TValue>>> recipe)
        {
            foreach (var change in recipe)
            {
                if (change.Kind != ChangeKind.Removed)
                    continue;
                RequireGroup(change.Value);
                if (!final.TryGetValue(change.Key, out var group))
                    throw new ReactiveException("Apply cannot remove a key that is not in the multiset.");
                foreach (var value in change.Value)
                {
                    var next = RemoveValue(group, value);
                    if (ReferenceEquals(next, group))
                        throw new ReactiveException("Apply cannot remove a value that is not in the multiset.");
                    group = next;
                }

                if (group.Count == 0)
                    final.Remove(change.Key);
                else
                    final.Set(change.Key, group);
            }

            foreach (var change in recipe)
            {
                if (change.Kind != ChangeKind.Added)
                    continue;
                RequireGroup(change.Value);
                if (final.Contains(change.Key))
                    throw new ReactiveException("Apply cannot add a key that is already in the multiset.");
                var group = _empty;
                foreach (var value in change.Value)
                    group = AddValue(group, value);
                if (group.Count > 0)
                    final.Set(change.Key, group);
            }

            foreach (var change in recipe)
            {
                if (change.Kind != ChangeKind.Updated)
                    continue;
                RequireGroup(change.Value);
                RequireGroup(change.PreviousValue);
                if (!final.TryGetValue(change.Key, out var group))
                    throw new ReactiveException("Apply cannot update a key that is not in the multiset.");
                var inner = change.Value.Diff(change.PreviousValue);
                foreach (var step in inner)
                {
                    if (step.Kind != ChangeKind.Removed)
                        continue;
                    var next = RemoveValue(group, step.Item);
                    if (ReferenceEquals(next, group))
                        throw new ReactiveException("Apply cannot remove a value that is not in the multiset.");
                    group = next;
                }

                foreach (var step in inner)
                {
                    if (step.Kind != ChangeKind.Added)
                        continue;
                    var next = AddValue(group, step.Item);
                    if (ReferenceEquals(next, group))
                        throw new ReactiveException("Apply cannot add a value that is already in the multiset.");
                    group = next;
                }

                foreach (var step in inner)
                {
                    if (step.Kind != ChangeKind.Updated)
                        continue;
                    if (!group.Contains(step.Item))
                        throw new ReactiveException("Apply cannot update a value that is not in the multiset.");
                    group = ReplaceValue(group, step.Item);
                }

                if (group.Count == 0)
                    final.Remove(change.Key);
                else
                    final.Set(change.Key, group);
            }
        }

        KeyMap Copy()
        {
            var map = NewMap();
            using (Reaction.Pause())
            {
                foreach (var entry in _map.Entries)
                    map.Set(entry.Key, entry.Value);
            }

            return map;
        }

        KeyMap Group(IEnumerable<KeyValuePair<TKey, TValue>> items)
        {
            var map = NewMap();
            foreach (var item in items)
            {
                RequireKey(item.Key);
                if (!map.TryGetValue(item.Key, out var group))
                    group = _empty;
                map.Set(item.Key, AddValue(group, item.Value));
            }

            return map;
        }

        KeyMap NewMap() => new KeyMap(_keysSorted, _keyEquality, _keyOrder);

        IReactiveSetVersion<TValue> Align(IReactiveSetVersion<TValue> stored, IReactiveSetVersion<TValue> desired)
        {
            var next = stored;
            foreach (var old in stored)
            {
                if (!desired.Contains(old))
                    next = RemoveValue(next, old);
            }

            foreach (var value in desired)
                next = AddValue(next, value);
            return next;
        }

        IReactiveSetVersion<TValue> AddValue(IReactiveSetVersion<TValue> group, TValue value)
        {
            if (_valuesSorted)
                return ((ReactiveSortedSet<TValue>.Version)group).Added(value);
            return ((ReactiveSet<TValue>.Version)group).Added(value);
        }

        IReactiveSetVersion<TValue> RemoveValue(IReactiveSetVersion<TValue> group, TValue value)
        {
            if (_valuesSorted)
                return ((ReactiveSortedSet<TValue>.Version)group).Removed(value);
            return ((ReactiveSet<TValue>.Version)group).Removed(value);
        }

        IReactiveSetVersion<TValue> ReplaceValue(IReactiveSetVersion<TValue> group, TValue value)
        {
            if (_valuesSorted)
                return ((ReactiveSortedSet<TValue>.Version)group).Replaced(value);
            return ((ReactiveSet<TValue>.Version)group).Replaced(value);
        }

        static void RequireKey(TKey key)
        {
            if (KeyCanBeNull && key == null)
                throw new ArgumentNullException(nameof(key));
        }

        static void RequireGroup(IReactiveSetVersion<TValue> group)
        {
            if (group == null)
                throw new ReactiveException("Apply cannot use a change that has no group.");
        }

        sealed class KeyMap
        {
            readonly bool _sorted;
            readonly IEqualityComparer<TKey> _equality;
            readonly IComparer<TKey> _order;
            readonly Dictionary<TKey, IReactiveSetVersion<TValue>> _hash;
            readonly SortedDictionary<TKey, IReactiveSetVersion<TValue>> _sortedMap;

            public KeyMap(bool sorted, IEqualityComparer<TKey> equality, IComparer<TKey> order)
            {
                _sorted = sorted;
                _equality = equality;
                _order = order;
                if (sorted)
                    _sortedMap = new SortedDictionary<TKey, IReactiveSetVersion<TValue>>(order);
                else
                    _hash = new Dictionary<TKey, IReactiveSetVersion<TValue>>(equality);
            }

            public IEnumerable<KeyValuePair<TKey, IReactiveSetVersion<TValue>>> Entries
            {
                get
                {
                    if (_sorted)
                        return _sortedMap;
                    return _hash;
                }
            }

            public KeyMap Branch()
            {
                var copy = new KeyMap(_sorted, _equality, _order);
                foreach (var entry in Entries)
                    copy.Set(entry.Key, entry.Value);
                return copy;
            }

            public bool Contains(TKey key) => TryGetValue(key, out _);

            public bool TryGetValue(TKey key, out IReactiveSetVersion<TValue> value)
            {
                if (_sorted)
                    return _sortedMap.TryGetValue(key, out value);
                return _hash.TryGetValue(key, out value);
            }

            public void Set(TKey key, IReactiveSetVersion<TValue> value)
            {
                if (_sorted)
                    _sortedMap[key] = value;
                else
                    _hash[key] = value;
            }

            public bool Remove(TKey key)
            {
                if (_sorted)
                    return _sortedMap.Remove(key);
                return _hash.Remove(key);
            }
        }
    }
}
