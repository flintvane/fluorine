using System;
using System.Collections;
using System.Collections.Generic;

namespace Fluorine
{
    public readonly struct MultiDictChange<TKey, TValue>(ChangeKind kind, TKey key, TValue value)
    {
        public ChangeKind Kind { get; } = kind;
        public TKey Key { get; } = key;

        /// <summary>The added value, or the removed value.</summary>
        public TValue Value { get; } = value;
    }

    /// <summary>
    /// A set of values for each key, published as immutable pictures.
    /// The multi-dictionary is a register: <see cref="Entries"/>, <see cref="Keys"/>, <see cref="Count"/>,
    /// <see cref="KeyCount"/> and enumeration record a read on it, and every change triggers it.
    /// <see cref="Entries"/> is the picture: compare two with
    /// <see cref="MultiDictVersion{TKey,TValue}.Diff"/>, pair by pair.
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
    public sealed class ReactiveMultiDictionary<TKey, TValue> : Register, IEnumerable<KeyValuePair<TKey, TValue>>
    {
        private static readonly bool KeyCanBeNull = default(TKey) == null;

        private readonly bool _keysSorted;
        private readonly bool _valuesSorted;
        private readonly IEqualityComparer<TKey> _keyEquality;
        private readonly IComparer<TKey> _keyOrder;
        private readonly IEqualityComparer<TValue> _valueEquality;
        private readonly IComparer<TValue> _valueOrder;
        private readonly SetVersion<TValue> _empty;
        private readonly ReactiveDictionary<TKey, SetVersion<TValue>> _map;
        private int _count;
        private MultiDictVersion<TKey, TValue> _version;

        public static ReactiveMultiDictionary<TKey, TValue> Create(IEqualityComparer<TKey> keyComp, IEqualityComparer<TValue> valComp)
            => new(false, false, keyComp, null, valComp);
        
        public static ReactiveMultiDictionary<TKey, TValue> Create(IEqualityComparer<TKey> keyComp, IComparer<TValue> valComp) 
            => new(false, true, keyComp, null, null, valComp);
      
        public static ReactiveMultiDictionary<TKey, TValue> Create(IComparer<TKey> keyComp, IEqualityComparer<TValue> valComp) 
            => new(true, false, null, keyComp, valComp);
     
        public static ReactiveMultiDictionary<TKey, TValue> Create(IComparer<TKey> keyComp, IComparer<TValue> valComp) 
            => new(true, true, null, keyComp, null, valComp);

        public static ReactiveMultiDictionary<TKey, TValue> Create(bool preferSortedKeys = false, bool preferSortedValues = false)
            => new(preferSortedKeys && TypeHelpers.IsComparable(typeof(TKey)), 
                   preferSortedValues && TypeHelpers.IsComparable(typeof(TValue)));

        public ReactiveMultiDictionary(
            bool keysSorted = false,
            bool valuesSorted = false,
            IEqualityComparer<TKey> keyEquality = null,
            IComparer<TKey> keyOrder = null,
            IEqualityComparer<TValue> valueEquality = null,
            IComparer<TValue> valueOrder = null)
            : this(null, keysSorted, valuesSorted, keyEquality, keyOrder, valueEquality, valueOrder, false)
        {
        }

        public ReactiveMultiDictionary(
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

        private ReactiveMultiDictionary(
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
                _empty = ReactiveHashedSet<TValue>.Version.CreateEmpty(_valueEquality, this);

            _map = CreateMap();
            if (items != null)
            {
                var seed = new List<DictChange<TKey, SetVersion<TValue>>>();
                foreach (var entry in Group(items))
                {
                    seed.Add(new DictChange<TKey, SetVersion<TValue>>(ChangeKind.Added, entry.Key, entry.Value, default));
                    _count += entry.Value.Count;
                }

                _map.Apply(seed);
            }

            using (Reaction.Pause())
                _version = new MultiDictVersion<TKey, TValue>(_map.Entries, _count, this);
        }

        public bool KeysSorted => _keysSorted;

        public bool ValuesSorted => _valuesSorted;

        /// <summary>The number of key/value pairs. A whole-multi-dictionary read.</summary>
        public int Count
        {
            get
            {
                RecordRead();
                lock (SyncRoot)
                    return _count;
            }
        }

        /// <summary>The number of keys. A whole-multi-dictionary read.</summary>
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
        /// The current picture. A whole-multi-dictionary read.
        /// The same published picture is the same instance.
        /// </summary>
        public MultiDictVersion<TKey, TValue> Entries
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

        public bool TryGetValues(TKey key, out SetVersion<TValue> values)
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
                var changes = new List<DictChange<TKey, SetVersion<TValue>>>();
                var count = _count;
                using (Reaction.Pause())
                {
                    foreach (var entry in _map.Entries)
                    {
                        if (!incoming.TryGetValue(entry.Key, out var desired))
                        {
                            changes.Add(new DictChange<TKey, SetVersion<TValue>>(
                                ChangeKind.Removed, entry.Key, entry.Value, default));
                            count -= entry.Value.Count;
                            continue;
                        }

                        incoming.Remove(entry.Key);
                        var aligned = Align(entry.Value, desired);
                        if (ReferenceEquals(aligned, entry.Value))
                            continue;
                        changes.Add(new DictChange<TKey, SetVersion<TValue>>(
                            ChangeKind.Updated, entry.Key, aligned, entry.Value));
                        count += aligned.Count - entry.Value.Count;
                    }
                }

                foreach (var entry in incoming)
                {
                    changes.Add(new DictChange<TKey, SetVersion<TValue>>(
                        ChangeKind.Added, entry.Key, entry.Value, default));
                    count += entry.Value.Count;
                }

                if (changes.Count == 0)
                    return false;
                _count = count;
                _map.Apply(changes);
                TriggerReactions();
                return true;
            }
        }

        /// <summary>
        /// Executes <paramref name="changes"/>, such as a <see cref="MultiDictVersion{TKey,TValue}.Diff"/>,
        /// as one picture. <see cref="ChangeKind.Removed"/> runs first, then <see cref="ChangeKind.Added"/>,
        /// with this multi-dictionary's comparisons. Removing an absent pair, adding a present one, or a change
        /// of kind <see cref="ChangeKind.Updated"/>, throws <see cref="ReactiveException"/> and leaves
        /// the multi-dictionary unchanged. Records no read.
        /// </summary>
        public bool Apply(IEnumerable<MultiDictChange<TKey, TValue>> changes)
        {
            if (changes == null)
                throw new ArgumentNullException(nameof(changes));
            var recipe = new List<MultiDictChange<TKey, TValue>>(changes);
            foreach (var change in recipe)
                RequireKey(change.Key);
            foreach (var change in recipe)
            {
                if (change.Kind == ChangeKind.Updated)
                    throw new ReactiveException("Apply cannot use an Updated change.");
            }

            lock (SyncRoot)
            {
                var touched = NewGroups();
                foreach (var change in recipe)
                {
                    if (change.Kind != ChangeKind.Removed)
                        continue;
                    var group = Current(touched, change.Key);
                    var next = RemoveValue(group, change.Value);
                    if (ReferenceEquals(next, group))
                        throw new ReactiveException("Apply cannot remove a pair that is not in the multi-dictionary.");
                    touched[change.Key] = next;
                }

                foreach (var change in recipe)
                {
                    if (change.Kind != ChangeKind.Added)
                        continue;
                    var group = Current(touched, change.Key);
                    var next = AddValue(group, change.Value);
                    if (ReferenceEquals(next, group))
                        throw new ReactiveException("Apply cannot add a pair that is already in the multi-dictionary.");
                    touched[change.Key] = next;
                }

                return Commit(touched);
            }
        }

        public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator() => Entries.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        // The inner dictionary shares this multi-dictionary's lock.
        private ReactiveDictionary<TKey, SetVersion<TValue>> CreateMap() =>
            _keysSorted
                ? new ReactiveSortedDictionary<TKey, SetVersion<TValue>>(_keyOrder, SyncRoot)
                : new ReactiveHashedDictionary<TKey, SetVersion<TValue>>(_keyEquality, SyncRoot);

        // Caller holds the lock.
        private MultiDictVersion<TKey, TValue> CurrentLocked()
        {
            DictionaryVersion<TKey, SetVersion<TValue>> groups;
            using (Reaction.Pause())
                groups = _map.Entries;
            if (!ReferenceEquals(_version.Groups, groups))
                _version = new MultiDictVersion<TKey, TValue>(groups, _count, this);
            return _version;
        }

        private bool TryPeek(TKey key, out SetVersion<TValue> group)
        {
            using (Reaction.Pause())
                return _map.TryGetValue(key, out group);
        }

        // Caller holds the lock.
        private SetVersion<TValue> Current(IDictionary<TKey, SetVersion<TValue>> touched, TKey key)
        {
            if (touched.TryGetValue(key, out var group))
                return group;
            if (TryPeek(key, out group))
                return group;
            return _empty;
        }

        // Caller holds the lock. Publishes the touched groups as one picture,
        // leaving out groups whose contents did not change.
        private bool Commit(IDictionary<TKey, SetVersion<TValue>> touched)
        {
            var changes = new List<DictChange<TKey, SetVersion<TValue>>>();
            var count = _count;
            foreach (var entry in touched)
            {
                var next = entry.Value;
                if (!TryPeek(entry.Key, out var stored))
                {
                    if (next.Count == 0)
                        continue;
                    changes.Add(new DictChange<TKey, SetVersion<TValue>>(
                        ChangeKind.Added, entry.Key, next, default));
                    count += next.Count;
                }
                else if (next.Count == 0)
                {
                    changes.Add(new DictChange<TKey, SetVersion<TValue>>(
                        ChangeKind.Removed, entry.Key, stored, default));
                    count -= stored.Count;
                }
                else if (next.Diff(stored).Length != 0)
                {
                    changes.Add(new DictChange<TKey, SetVersion<TValue>>(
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

        private IDictionary<TKey, SetVersion<TValue>> Group(IEnumerable<KeyValuePair<TKey, TValue>> items)
        {
            var map = NewGroups();
            foreach (var item in items)
            {
                RequireKey(item.Key);
                if (!map.TryGetValue(item.Key, out var group))
                    group = _empty;
                map[item.Key] = AddValue(group, item.Value);
            }

            return map;
        }

        // A scratch map from key to group, in the key comparison of this multi-dictionary.
        private IDictionary<TKey, SetVersion<TValue>> NewGroups()
        {
            if (_keysSorted)
                return new SortedDictionary<TKey, SetVersion<TValue>>(_keyOrder);
            return new Dictionary<TKey, SetVersion<TValue>>(_keyEquality);
        }

        private SetVersion<TValue> Align(SetVersion<TValue> stored, SetVersion<TValue> desired)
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

        private SetVersion<TValue> AddValue(SetVersion<TValue> group, TValue value)
        {
            if (_valuesSorted)
                return ((ReactiveSortedSet<TValue>.Version)group).Added(value);
            return ((ReactiveHashedSet<TValue>.Version)group).Added(value);
        }

        private SetVersion<TValue> RemoveValue(SetVersion<TValue> group, TValue value)
        {
            if (_valuesSorted)
                return ((ReactiveSortedSet<TValue>.Version)group).Removed(value);
            return ((ReactiveHashedSet<TValue>.Version)group).Removed(value);
        }

        private static void RequireKey(TKey key)
        {
            if (KeyCanBeNull && key == null)
                throw new ArgumentNullException(nameof(key));
        }
    }

    /// <summary>
    /// One published picture of a <see cref="ReactiveMultiDictionary{TKey,TValue}"/>.
    /// Diff compares it with an earlier picture of the same multi-dictionary, pair by pair.
    /// Reads on it record nothing.... (TODO: why not?)
    /// </summary>
    public sealed class MultiDictVersion<TKey, TValue> : IEnumerable<KeyValuePair<TKey, TValue>>
    {
        private readonly ReactiveMultiDictionary<TKey, TValue> _owner;

        internal MultiDictVersion(
            DictionaryVersion<TKey, SetVersion<TValue>> groups,
            int count,
            ReactiveMultiDictionary<TKey, TValue> owner)
        {
            Groups = groups;
            Count = count;
            _owner = owner;
        }

        internal DictionaryVersion<TKey, SetVersion<TValue>> Groups { get; }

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

        public bool TryGetValues(TKey key, out SetVersion<TValue> values) =>
            Groups.TryGetValue(key, out values);

        public MultiDictChange<TKey, TValue>[] Diff(MultiDictVersion<TKey, TValue> previous)
        {
            if (previous != null && !ReferenceEquals(previous._owner, _owner))
                throw new ReactiveException("Versions can only be compared if they come from the same multi-dictionary.");
            var changes = new List<MultiDictChange<TKey, TValue>>();
            foreach (var change in Groups.Diff(previous?.Groups))
            {
                if (change.Kind == ChangeKind.Updated)
                {
                    foreach (var step in change.Value.Diff(change.PreviousValue))
                    {
                        if (step.Kind == ChangeKind.Updated)
                        {
                            changes.Add(new MultiDictChange<TKey, TValue>(ChangeKind.Removed, change.Key, step.Previous));
                            changes.Add(new MultiDictChange<TKey, TValue>(ChangeKind.Added, change.Key, step.Item));
                        }
                        else
                        {
                            changes.Add(new MultiDictChange<TKey, TValue>(step.Kind, change.Key, step.Item));
                        }
                    }
                }
                else
                {
                    foreach (var value in change.Value)
                        changes.Add(new MultiDictChange<TKey, TValue>(change.Kind, change.Key, value));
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
}
