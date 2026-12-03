using System;
using System.Collections;
using System.Collections.Generic;

namespace Fluorine
{
    /// <summary>
    /// A set of values for each key, published as immutable pictures.
    /// The multiset is a register: <see cref="Entries"/>, <see cref="Keys"/>, <see cref="Count"/>,
    /// <see cref="KeyCount"/> and enumeration record a read on it, and every change triggers it.
    /// <see cref="Entries"/> is the picture: compare two with
    /// <see cref="IReactiveMultiSetVersion{TKey,TValue}.Diff"/>, pair by pair.
    /// <see cref="ContainsKey"/> subscribes to that key's presence.
    /// <see cref="TryGetValues"/> and <see cref="Contains"/> subscribe to that key's group.
    /// <see cref="Count"/> is the number of pairs. <see cref="KeyCount"/> is the number of keys.
    /// Hash keys and hash values use <see cref="IEqualityComparer{T}"/>.
    /// Sorted keys and sorted values use <see cref="IComparer{T}"/>.
    /// A hash must stay stable while that key or value is present.
    /// A sorted comparison must stay stable in the same way. A null key is rejected.
    /// An equal value already stored under that key is left in place.
    /// A key leaves with its last value.
    /// </summary>
    public sealed class ReactiveMultiSet<TKey, TValue> : Register, IEnumerable<KeyValuePair<TKey, TValue>>
    {
        private static readonly bool KeyCanBeNull = default(TKey) == null;

        private readonly bool _keysSorted;
        private readonly bool _valuesSorted;
        private readonly IEqualityComparer<TKey> _keyEquality;
        private readonly IComparer<TKey> _keyOrder;
        private readonly IEqualityComparer<TValue> _valueEquality;
        private readonly IComparer<TValue> _valueOrder;
        private readonly IReactiveSetVersion<TValue> _empty;
        private readonly IReactiveDictionary<TKey, IReactiveSetVersion<TValue>> _map;
        private int _count;
        private Version _version;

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

        private ReactiveMultiSet(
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

            _map = CreateMap();
            if (items != null)
            {
                var seed = new List<DictChange<TKey, IReactiveSetVersion<TValue>>>();
                foreach (var entry in Group(items).Entries)
                {
                    seed.Add(new DictChange<TKey, IReactiveSetVersion<TValue>>(ChangeKind.Added, entry.Key, entry.Value, default));
                    _count += entry.Value.Count;
                }

                _map.Apply(seed);
            }

            using (Reaction.Pause())
                _version = new Version(_map.Entries, _count, this);
        }

        public bool KeysSorted => _keysSorted;

        public bool ValuesSorted => _valuesSorted;

        /// <summary>The number of key/value pairs. A whole-multiset read.</summary>
        public int Count
        {
            get
            {
                RecordRead();
                lock (SyncRoot)
                    return _count;
            }
        }

        /// <summary>The number of keys. A whole-multiset read.</summary>
        public int KeyCount
        {
            get
            {
                RecordRead();
                lock (SyncRoot)
                    return CurrentLocked().KeyCount;
            }
        }

        /// <summary>
        /// The current picture. A whole-multiset read.
        /// The same published picture is the same instance.
        /// </summary>
        public IReactiveMultiSetVersion<TKey, TValue> Entries
        {
            get
            {
                RecordRead();
                lock (SyncRoot)
                    return CurrentLocked();
            }
        }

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
            lock (SyncRoot)
            {
                if (!TryPeek(key, out var group))
                {
                    _count++;
                    _map.Add(key, AddValue(_empty, value));
                    TriggerReactions();
                    return true;
                }

                var next = AddValue(group, value);
                if (ReferenceEquals(next, group))
                    return false;
                _count++;
                _map.SetValue(key, next);
                TriggerReactions();
                return true;
            }
        }

        public bool Remove(TKey key)
        {
            RequireKey(key);
            lock (SyncRoot)
            {
                if (!TryPeek(key, out var group))
                    return false;
                _count -= group.Count;
                _map.Remove(key);
                TriggerReactions();
                return true;
            }
        }

        public bool Remove(TKey key, TValue value)
        {
            RequireKey(key);
            lock (SyncRoot)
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
                TriggerReactions();
                return true;
            }
        }

        public void Clear()
        {
            lock (SyncRoot)
            {
                if (_count == 0)
                    return;
                _count = 0;
                _map.Clear();
                TriggerReactions();
            }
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
            lock (SyncRoot)
            {
                var touched = NewMap();
                using (Reaction.Pause())
                {
                    foreach (var entry in _map.Entries)
                    {
                        if (incoming.TryGetValue(entry.Key, out var desired))
                        {
                            incoming.Remove(entry.Key);
                            touched.Set(entry.Key, Align(entry.Value, desired));
                        }
                        else
                        {
                            touched.Set(entry.Key, _empty);
                        }
                    }
                }

                foreach (var entry in incoming.Entries)
                    touched.Set(entry.Key, entry.Value);
                return Commit(touched);
            }
        }

        /// <summary>
        /// Executes <paramref name="changes"/>, such as a <see cref="IReactiveMultiSetVersion{TKey,TValue}.Diff"/>,
        /// as one picture. <see cref="ChangeKind.Removed"/> runs first, then <see cref="ChangeKind.Added"/>,
        /// with this multiset's comparisons. Removing an absent pair, adding a present one, or a change
        /// of kind <see cref="ChangeKind.Updated"/>, throws <see cref="ReactiveException"/> and leaves
        /// the multiset unchanged. Records no read.
        /// </summary>
        public bool Apply(IEnumerable<MultiSetChange<TKey, TValue>> changes)
        {
            if (changes == null)
                throw new ArgumentNullException(nameof(changes));
            var recipe = new List<MultiSetChange<TKey, TValue>>(changes);
            foreach (var change in recipe)
                RequireKey(change.Key);
            foreach (var change in recipe)
            {
                if (change.Kind == ChangeKind.Updated)
                    throw new ReactiveException("Apply cannot use an Updated change.");
            }

            lock (SyncRoot)
            {
                var touched = NewMap();
                foreach (var change in recipe)
                {
                    if (change.Kind != ChangeKind.Removed)
                        continue;
                    var group = Current(touched, change.Key);
                    var next = RemoveValue(group, change.Value);
                    if (ReferenceEquals(next, group))
                        throw new ReactiveException("Apply cannot remove a pair that is not in the multiset.");
                    touched.Set(change.Key, next);
                }

                foreach (var change in recipe)
                {
                    if (change.Kind != ChangeKind.Added)
                        continue;
                    var group = Current(touched, change.Key);
                    var next = AddValue(group, change.Value);
                    if (ReferenceEquals(next, group))
                        throw new ReactiveException("Apply cannot add a pair that is already in the multiset.");
                    touched.Set(change.Key, next);
                }

                return Commit(touched);
            }
        }

        public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator() => Entries.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        // The inner dictionary shares this multiset's lock.
        private IReactiveDictionary<TKey, IReactiveSetVersion<TValue>> CreateMap()
        {
            if (_keysSorted)
                return new ReactiveSortedDictionary<TKey, IReactiveSetVersion<TValue>>(_keyOrder, SyncRoot);
            return new ReactiveDictionary<TKey, IReactiveSetVersion<TValue>>(_keyEquality, SyncRoot);
        }

        // Caller holds the lock.
        private Version CurrentLocked()
        {
            IReactiveDictionaryVersion<TKey, IReactiveSetVersion<TValue>> groups;
            using (Reaction.Pause())
                groups = _map.Entries;
            if (!ReferenceEquals(_version.Groups, groups))
                _version = new Version(groups, _count, this);
            return _version;
        }

        private bool TryPeek(TKey key, out IReactiveSetVersion<TValue> group)
        {
            using (Reaction.Pause())
                return _map.TryGetValue(key, out group);
        }

        // Caller holds the lock.
        private IReactiveSetVersion<TValue> Current(KeyMap touched, TKey key)
        {
            if (touched.TryGetValue(key, out var group))
                return group;
            if (TryPeek(key, out group))
                return group;
            return _empty;
        }

        // Caller holds the lock. Publishes the touched groups as one picture,
        // leaving out groups whose contents did not change.
        private bool Commit(KeyMap touched)
        {
            var changes = new List<DictChange<TKey, IReactiveSetVersion<TValue>>>();
            var count = _count;
            foreach (var entry in touched.Entries)
            {
                var next = entry.Value;
                if (!TryPeek(entry.Key, out var stored))
                {
                    if (next.Count == 0)
                        continue;
                    changes.Add(new DictChange<TKey, IReactiveSetVersion<TValue>>(
                        ChangeKind.Added, entry.Key, next, default));
                    count += next.Count;
                }
                else if (next.Count == 0)
                {
                    changes.Add(new DictChange<TKey, IReactiveSetVersion<TValue>>(
                        ChangeKind.Removed, entry.Key, stored, default));
                    count -= stored.Count;
                }
                else if (next.Diff(stored).Length != 0)
                {
                    changes.Add(new DictChange<TKey, IReactiveSetVersion<TValue>>(
                        ChangeKind.Updated, entry.Key, next, stored));
                    count += next.Count - stored.Count;
                }
            }

            if (changes.Count == 0)
                return false;
            _count = count;
            _map.Apply(changes);
            TriggerReactions();
            return true;
        }

        private KeyMap Group(IEnumerable<KeyValuePair<TKey, TValue>> items)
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

        private KeyMap NewMap() => new KeyMap(_keysSorted, _keyEquality, _keyOrder);

        private IReactiveSetVersion<TValue> Align(IReactiveSetVersion<TValue> stored, IReactiveSetVersion<TValue> desired)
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

        private IReactiveSetVersion<TValue> AddValue(IReactiveSetVersion<TValue> group, TValue value)
        {
            if (_valuesSorted)
                return ((ReactiveSortedSet<TValue>.Version)group).Added(value);
            return ((ReactiveSet<TValue>.Version)group).Added(value);
        }

        private IReactiveSetVersion<TValue> RemoveValue(IReactiveSetVersion<TValue> group, TValue value)
        {
            if (_valuesSorted)
                return ((ReactiveSortedSet<TValue>.Version)group).Removed(value);
            return ((ReactiveSet<TValue>.Version)group).Removed(value);
        }

        private static void RequireKey(TKey key)
        {
            if (KeyCanBeNull && key == null)
                throw new ArgumentNullException(nameof(key));
        }

        /// <summary>
        /// One published picture of a <see cref="ReactiveMultiSet{TKey,TValue}"/>.
        /// Reads on it record nothing.
        /// </summary>
        public sealed class Version : IReactiveMultiSetVersion<TKey, TValue>
        {
            private readonly ReactiveMultiSet<TKey, TValue> _owner;

            internal Version(
                IReactiveDictionaryVersion<TKey, IReactiveSetVersion<TValue>> groups,
                int count,
                ReactiveMultiSet<TKey, TValue> owner)
            {
                Groups = groups;
                Count = count;
                _owner = owner;
            }

            internal IReactiveDictionaryVersion<TKey, IReactiveSetVersion<TValue>> Groups { get; }

            public int Count { get; }

            public int KeyCount => Groups.Count;

            public IEnumerable<TKey> Keys => Groups.Keys;

            public bool ContainsKey(TKey key) => Groups.ContainsKey(key);

            public bool Contains(TKey key, TValue value)
            {
                if (!Groups.TryGetValue(key, out var group))
                    return false;
                return group.Contains(value);
            }

            public bool TryGetValues(TKey key, out IReactiveSetVersion<TValue> values) =>
                Groups.TryGetValue(key, out values);

            public MultiSetChange<TKey, TValue>[] Diff(IReactiveMultiSetVersion<TKey, TValue> previous)
            {
                var older = previous as Version;
                if (previous != null && (older == null || !ReferenceEquals(older._owner, _owner)))
                    throw new ReactiveException("Versions can only be compared if they come from the same multiset.");
                var changes = new List<MultiSetChange<TKey, TValue>>();
                foreach (var change in Groups.Diff(older?.Groups))
                {
                    if (change.Kind == ChangeKind.Updated)
                    {
                        foreach (var step in change.Value.Diff(change.PreviousValue))
                        {
                            if (step.Kind == ChangeKind.Updated)
                            {
                                changes.Add(new MultiSetChange<TKey, TValue>(ChangeKind.Removed, change.Key, step.Previous));
                                changes.Add(new MultiSetChange<TKey, TValue>(ChangeKind.Added, change.Key, step.Item));
                            }
                            else
                            {
                                changes.Add(new MultiSetChange<TKey, TValue>(step.Kind, change.Key, step.Item));
                            }
                        }
                    }
                    else
                    {
                        foreach (var value in change.Value)
                            changes.Add(new MultiSetChange<TKey, TValue>(change.Kind, change.Key, value));
                    }
                }

                return changes.Count == 0 ? [] : [.. changes];
            }

            public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator()
            {
                foreach (var entry in Groups)
                {
                    foreach (var value in entry.Value)
                        yield return new KeyValuePair<TKey, TValue>(entry.Key, value);
                }
            }

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        private sealed class KeyMap
        {
            private readonly bool _sorted;
            private readonly Dictionary<TKey, IReactiveSetVersion<TValue>> _hash;
            private readonly SortedDictionary<TKey, IReactiveSetVersion<TValue>> _sortedMap;

            public KeyMap(bool sorted, IEqualityComparer<TKey> equality, IComparer<TKey> order)
            {
                _sorted = sorted;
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
