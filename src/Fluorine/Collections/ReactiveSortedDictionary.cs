using System;
using System.Collections;
using System.Collections.Generic;

namespace Fluorine
{
    /// <summary>
    /// The ordered <see cref="ReactiveDictionary{TKey,TValue}"/>: keys are matched and kept in the order of an
    /// <see cref="IComparer{T}"/>. Create one with <see cref="ReactiveDictionary{TKey,TValue}.Create(IComparer{TKey})"/>,
    /// or with <see cref="ReactiveDictionary{TKey,TValue}.Create(bool)"/> when <typeparamref name="TKey"/> is comparable.
    /// </summary>
    /// <remarks>
    /// <para>Ordering replaces <c>Equals</c> and <c>GetHashCode</c> for the keys: two keys the comparer reports as
    /// zero are the same key. A comparison result must stay stable while the key is present. Enumeration of the
    /// dictionary, of its pictures, of <see cref="Keys"/> and <see cref="Values"/>, and <c>Diff</c>, run in key
    /// order. Values are compared with <see cref="object.Equals(object, object)"/>. A null key throws
    /// <see cref="ArgumentNullException"/>. Replacing a value keeps the stored key instance.</para>
    /// <para>All reading, writing and triggering rules are those of <see cref="ReactiveDictionary{TKey,TValue}"/>.
    /// A picture shares unchanged blocks with the picture it was built from and does not point back at it, so a
    /// picture nobody holds can be collected. See semantics-cs.md 12.1–12.17 and 12.24–12.26.</para>
    /// </remarks>
    /// <typeparam name="TKey">The key type.</typeparam>
    /// <typeparam name="TValue">The value type.</typeparam>
    public sealed class ReactiveSortedDictionary<TKey, TValue> : ReactiveDictionary<TKey, TValue>
    {
        const string MissingKeyMessage = "The given key was not present in the dictionary.";
        static readonly bool KeyCanBeNull = default(TKey) == null;

        readonly IComparer<TKey> _keys;
        private readonly object _syncRoot;
        readonly KeyOrder _order;
        readonly SortedDictionary<TKey, Slot> _slots;
        readonly Version _empty;
        Version _version;

        /// <summary>
        /// Creates an empty dictionary with <see cref="Comparer{TKey}.Default"/>. <see cref="ReactiveDictionary{TKey,TValue}.Create(bool)"/>
        /// is the usual way to make a dictionary.
        /// </summary>
        public ReactiveSortedDictionary()
            : this((IComparer<TKey>)null)
        {
        }

        /// <summary>
        /// Creates an empty dictionary that orders and matches keys with <paramref name="comparer"/>.
        /// </summary>
        /// <param name="comparer">The comparer for the keys. Null means <see cref="Comparer{TKey}.Default"/>.</param>
        public ReactiveSortedDictionary(IComparer<TKey> comparer)
        {
            _keys = comparer ?? Comparer<TKey>.Default;
            _syncRoot = this;
            _order = new KeyOrder(_keys);
            _empty = Version.CreateEmpty(_order, this);
            _version = _empty;
            _slots = new SortedDictionary<TKey, Slot>(_keys);
        }

        // A collection that holds this dictionary shares its lock and listener list with it.
        internal ReactiveSortedDictionary(IComparer<TKey> comparer, object syncRoot)
            : this(comparer)
        {
            _syncRoot = syncRoot;
        }

        /// <inheritdoc/>
        protected override object SyncRoot => _syncRoot;

        /// <summary>
        /// Creates a dictionary that starts with the entries of <paramref name="items"/>, with <see cref="Comparer{TKey}.Default"/>.
        /// Construction triggers nothing.
        /// </summary>
        /// <param name="items">The initial entries.</param>
        /// <exception cref="ArgumentNullException"><paramref name="items"/> is null, or one of its keys is null.</exception>
        public ReactiveSortedDictionary(IEnumerable<KeyValuePair<TKey, TValue>> items)
            : this(items, null)
        {
        }

        /// <summary>
        /// Creates a dictionary that starts with the entries of <paramref name="items"/>, ordering and matching
        /// keys with <paramref name="comparer"/>. Construction triggers nothing.
        /// </summary>
        /// <param name="items">The initial entries.</param>
        /// <param name="comparer">The comparer for the keys. Null means <see cref="Comparer{TKey}.Default"/>.</param>
        /// <exception cref="ArgumentNullException"><paramref name="items"/> is null, or one of its keys is null.</exception>
        public ReactiveSortedDictionary(IEnumerable<KeyValuePair<TKey, TValue>> items, IComparer<TKey> comparer)
            : this(comparer)
        {
            if (items == null)
                throw new ArgumentNullException(nameof(items));
            var version = _empty;
            foreach (var item in items)
            {
                RequireKey(item.Key);
                version = version.Added(item.Key, item.Value);
            }

            _version = version.Count == 0 ? _empty : version;
        }

        /// <summary>The comparer that orders and matches the keys of this dictionary.</summary>
        /// <remarks>See semantics-cs.md 12.24.</remarks>
        public IComparer<TKey> Comparer => _keys;
        
        /// <inheritdoc/>
        public override DictionaryVersion<TKey, TValue> Entries
        {
            get
            {
                RecordRead();
                lock (SyncRoot)
                    return _version;
            }
        }

        /// <inheritdoc/>
        public override int Count
        {
            get
            {
                RecordRead();
                lock (SyncRoot)
                    return _version.Count;
            }
        }

        /// <inheritdoc/>
        public override TValue this[TKey key]
        {
            get
            {
                if (!TryGetValue(key, out var value))
                    throw new KeyNotFoundException(MissingKeyMessage);
                return value;
            }
            set => SetValue(key, value);
        }

        /// <inheritdoc/>
        public override bool ContainsKey(TKey key)
        {
            RequireKey(key);
            Version version;
            if (!Reaction.IsRecording)
            {
                lock (SyncRoot)
                    version = _version;
                return version.ContainsKey(key);
            }

            // Subscribe before reading, and keep that pair atomic with publication.
            lock (SyncRoot)
            {
                GetOrCreatePresence(key).RecordRead();
                version = _version;
            }

            return version.ContainsKey(key);
        }

        /// <inheritdoc/>
        public override bool TryGetValue(TKey key, out TValue value)
        {
            RequireKey(key);
            Version version;
            if (!Reaction.IsRecording)
            {
                lock (SyncRoot)
                    version = _version;
                return version.TryGetValue(key, out value);
            }

            lock (SyncRoot)
            {
                GetOrCreateValue(key).RecordRead();
                version = _version;
            }

            return version.TryGetValue(key, out value);
        }

        /// <inheritdoc/>
        public override bool Add(TKey key, TValue value)
        {
            RequireKey(key);
            while (true)
            {
                Version current;
                lock (SyncRoot)
                    current = _version;
                var next = current.Added(key, value);
                if (ReferenceEquals(next, current))
                {
                    if (Still(current))
                        return false;
                    continue;
                }

                if (Publish(current, next, key, true, true))
                    return true;
            }
        }

        /// <inheritdoc/>
        public override bool SetValue(TKey key, TValue value) => SetValue(key, value, out _);

        /// <inheritdoc/>
        public override bool SetValue(TKey key, TValue value, out TValue oldValue)
        {
            RequireKey(key);
            while (true)
            {
                Version current;
                lock (SyncRoot)
                    current = _version;
                var next = current.Set(key, value, out oldValue, out var changed, out var inserted);
                if (!changed)
                {
                    if (Still(current))
                        return false;
                    continue;
                }

                if (Publish(current, next, key, inserted, true))
                    return true;
            }
        }

        /// <inheritdoc/>
        public override bool Remove(TKey key)
        {
            RequireKey(key);
            while (true)
            {
                Version current;
                lock (SyncRoot)
                    current = _version;
                var next = current.Removed(key);
                if (ReferenceEquals(next, current))
                {
                    if (Still(current))
                        return false;
                    continue;
                }

                if (next.Count == 0)
                    next = _empty;
                if (Publish(current, next, key, true, true))
                    return true;
            }
        }

        /// <inheritdoc/>
        public override bool Apply(IEnumerable<DictChange<TKey, TValue>> changes)
        {
            if (changes == null)
                throw new ArgumentNullException(nameof(changes));

            var recipe = new List<DictChange<TKey, TValue>>(changes);
            foreach (var change in recipe)
                RequireKey(change.Key);

            while (true)
            {
                Version current;
                lock (SyncRoot)
                    current = _version;

                var next = current;
                foreach (var change in recipe)
                {
                    if (change.Kind == ChangeKind.Removed)
                    {
                        if (!next.ContainsKey(change.Key))
                            throw new ReactiveException("Apply cannot remove a key that is not in the dictionary.");
                        next = next.Removed(change.Key);
                    }
                }

                foreach (var change in recipe)
                {
                    if (change.Kind == ChangeKind.Added)
                    {
                        if (next.ContainsKey(change.Key))
                            throw new ReactiveException("Apply cannot add a key that is already in the dictionary.");
                        next = next.Added(change.Key, change.Value);
                    }
                }

                foreach (var change in recipe)
                {
                    if (change.Kind == ChangeKind.Updated)
                    {
                        if (!next.ContainsKey(change.Key))
                            throw new ReactiveException("Apply cannot update a key that is not in the dictionary.");
                        next = next.Set(change.Key, change.Value, out _, out _, out _);
                    }
                }


                var net = next.Diff(current);
                if (net.Length == 0)
                {
                    if (Still(current))
                        return false;
                    continue;
                }

                if (next.Count == 0)
                    next = _empty;

                var presences = new List<Presence>();
                var valueWatches = new List<ValueWatch>();
                lock (SyncRoot)
                {
                    if (!ReferenceEquals(_version, current))
                        continue;
                    foreach (var change in net)
                    {
                        TryGetWatches(change.Key, out var presence, out var valueWatch);
                        if (presence != null && change.Kind != ChangeKind.Updated)
                            presences.Add(presence);
                        if (valueWatch != null)
                            valueWatches.Add(valueWatch);
                    }

                    _version = next;
                }

                TriggerReactions();
                foreach (var presence in presences)
                    presence.TriggerReactions();
                foreach (var valueWatch in valueWatches)
                    valueWatch.TriggerReactions();
                return true;
            }
        }

        /// <inheritdoc/>
        public override void Clear()
        {
            Version previous;
            lock (SyncRoot)
            {
                previous = _version;
                if (previous.Count == 0)
                    return;
                _version = _empty;
            }

            TriggerReactions();
            foreach (var item in previous)
            {
                Presence presence;
                ValueWatch valueWatch;
                lock (SyncRoot)
                    TryGetWatches(item.Key, out presence, out valueWatch);
                if (presence != null)
                    presence.TriggerReactions();
                if (valueWatch != null)
                    valueWatch.TriggerReactions();
            }
        }

        /// <inheritdoc/>
        public override IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator() => Entries.GetEnumerator();

        /// <inheritdoc/>
        public override IEnumerable<TKey> Keys => Entries.Keys;

        /// <inheritdoc/>
        public override IEnumerable<TValue> Values => Entries.Values;

        internal int WatchedPresences
        {
            get
            {
                lock (SyncRoot)
                    return CountWatches(true);
            }
        }

        internal int WatchedValues
        {
            get
            {
                lock (SyncRoot)
                    return CountWatches(false);
            }
        }

        internal void CheckInvariants()
        {
            Version version;
            lock (SyncRoot)
                version = _version;
            version.Check();
        }

        static void RequireKey(TKey key)
        {
            if (KeyCanBeNull && key == null)
                throw new ArgumentNullException(nameof(key));
        }

        bool Still(Version current)
        {
            lock (SyncRoot)
                return ReferenceEquals(_version, current);
        }

        bool Publish(Version current, Version next, TKey key, bool presenceChanged, bool valueChanged)
        {
            Presence presence;
            ValueWatch valueWatch;
            lock (SyncRoot)
            {
                if (!ReferenceEquals(_version, current))
                    return false;
                _version = next;
                TryGetWatches(key, out presence, out valueWatch);
            }

            TriggerReactions();
            if (presenceChanged && presence != null)
                presence.TriggerReactions();
            if (valueChanged && valueWatch != null)
                valueWatch.TriggerReactions();
            return true;
        }

        int CountWatches(bool presence)
        {
            var count = 0;
            foreach (var slot in _slots.Values)
            {
                if (presence ? slot.Presence != null : slot.Value != null)
                    count++;
            }

            return count;
        }

        Presence GetOrCreatePresence(TKey key)
        {
            var slot = GetOrCreateSlot(key);
            if (slot.Presence == null)
                slot.Presence = new Presence(this, key);
            return slot.Presence;
        }

        ValueWatch GetOrCreateValue(TKey key)
        {
            var slot = GetOrCreateSlot(key);
            if (slot.Value == null)
                slot.Value = new ValueWatch(this, key);
            return slot.Value;
        }

        Slot GetOrCreateSlot(TKey key)
        {
            if (!_slots.TryGetValue(key, out var slot))
            {
                slot = new Slot();
                _slots.Add(key, slot);
            }

            return slot;
        }

        bool TryGetWatches(TKey key, out Presence presence, out ValueWatch valueWatch)
        {
            presence = null;
            valueWatch = null;
            if (!_slots.TryGetValue(key, out var slot))
                return false;
            presence = slot.Presence;
            valueWatch = slot.Value;
            return presence != null || valueWatch != null;
        }

        // Caller holds the dictionary lock.
        void RemovePresenceLocked(Presence presence)
        {
            if (!_slots.TryGetValue(presence.Key, out var slot) || !ReferenceEquals(slot.Presence, presence))
                return;
            slot.Presence = null;
            if (slot.Value == null)
                _slots.Remove(presence.Key);
        }

        // Caller holds the dictionary lock.
        void RemoveValueLocked(ValueWatch valueWatch)
        {
            if (!_slots.TryGetValue(valueWatch.Key, out var slot) || !ReferenceEquals(slot.Value, valueWatch))
                return;
            slot.Value = null;
            if (slot.Presence == null)
                _slots.Remove(valueWatch.Key);
        }

        sealed class Slot
        {
            public Presence Presence;
            public ValueWatch Value;
        }

        sealed class Presence(ReactiveSortedDictionary<TKey, TValue> owner, TKey key) : Register
        {
            int _listeners;

            public TKey Key { get; } = key;

            protected override object SyncRoot => owner.SyncRoot;

            internal override bool AddListener(Reaction reaction)
            {
                if (reaction == null)
                    return false;
                lock (SyncRoot)
                {
                    if (!AddListenerLocked(reaction))
                        return false;
                    _listeners++;
                    return true;
                }
            }

            internal override bool RemoveListener(Reaction reaction)
            {
                if (reaction == null)
                    return false;
                lock (SyncRoot)
                {
                    if (!RemoveListenerLocked(reaction))
                        return false;
                    _listeners--;
                    if (_listeners == 0)
                        owner.RemovePresenceLocked(this);
                    return true;
                }
            }
        }

        sealed class ValueWatch(ReactiveSortedDictionary<TKey, TValue> owner, TKey key) : Register
        {
            int _listeners;

            public TKey Key { get; } = key;

            protected override object SyncRoot => owner.SyncRoot;

            internal override bool AddListener(Reaction reaction)
            {
                if (reaction == null)
                    return false;
                lock (SyncRoot)
                {
                    if (!AddListenerLocked(reaction))
                        return false;
                    _listeners++;
                    return true;
                }
            }

            internal override bool RemoveListener(Reaction reaction)
            {
                if (reaction == null)
                    return false;
                lock (SyncRoot)
                {
                    if (!RemoveListenerLocked(reaction))
                        return false;
                    _listeners--;
                    if (_listeners == 0)
                        owner.RemoveValueLocked(this);
                    return true;
                }
            }
        }

        internal readonly struct Entry(TKey key, TValue value)
        {
            public readonly TKey Key = key;
            public readonly TValue Value = value;
        }

        internal sealed class KeyOrder(IComparer<TKey> keys) : IComparer<Entry>
        {
            public int Compare(Entry x, Entry y)
            {
                return keys.Compare(x.Key, y.Key);
            }
        }

        readonly struct ValueUpdate : BlockTree<Entry>.IReplace
        {
            public bool Replace(Entry existing, Entry incoming, out Entry stored)
            {
                if (Equals(existing.Value, incoming.Value))
                {
                    stored = existing;
                    return false;
                }

                stored = new Entry(existing.Key, incoming.Value);
                return true;
            }
        }

        /// <summary>
        /// The picture type of <see cref="ReactiveSortedDictionary{TKey,TValue}"/>, returned by <see cref="Entries"/> as a
        /// <see cref="DictionaryVersion{TKey,TValue}"/>.
        /// </summary>
        /// <remarks>
        /// It never changes and reads on it record nothing. Enumeration and <c>Diff</c> run in key order.
        /// See semantics-cs.md 12.11–12.15 and 12.25.
        /// </remarks>
        public sealed class Version : DictionaryVersion<TKey, TValue>
        {
            readonly KeyOrder _order;
            readonly BlockTree<Entry>.Node _root;
            readonly ReactiveSortedDictionary<TKey, TValue> _owner;

            Version(BlockTree<Entry>.Node root, KeyOrder order, ReactiveSortedDictionary<TKey, TValue> owner)
            {
                _root = root;
                _order = order;
                _owner = owner;
            }

            internal static Version CreateEmpty(KeyOrder order, ReactiveSortedDictionary<TKey, TValue> owner)
            {
                return new Version(null, order, owner);
            }

            /// <inheritdoc/>
            public override int Count => _root?.Count ?? 0;

            /// <inheritdoc/>
            public override TValue this[TKey key]
            {
                get
                {
                    if (!TryGetValue(key, out var value))
                        throw new KeyNotFoundException(MissingKeyMessage);
                    return value;
                }
            }

            /// <inheritdoc/>
            public override bool ContainsKey(TKey key)
            {
                RequireKey(key);
                return BlockTree<Entry>.TryGet(_root, new Entry(key, default), _order, out _);
            }

            /// <inheritdoc/>
            public override bool TryGetValue(TKey key, out TValue value)
            {
                RequireKey(key);
                if (!BlockTree<Entry>.TryGet(_root, new Entry(key, default), _order, out var stored))
                {
                    value = default;
                    return false;
                }

                value = stored.Value;
                return true;
            }

            internal int IndexOf(TKey key) => BlockTree<Entry>.IndexOf(_root, new Entry(key, default), _order);

            /// <inheritdoc/>
            public override DictChange<TKey, TValue>[] Diff(DictionaryVersion<TKey, TValue> previous)
            {
                var older = previous as Version;
                if (previous != null && older == null 
                    || older != null && !ReferenceEquals(older._owner, _owner))
                    throw new ReactiveException("Versions can only be compared if they come from the same dictionary.");
                var older1 = older?._root;
                if (ReferenceEquals(_root, older1))
                    return [];
                var changes = new List<DictChange<TKey,TValue>>();
                BlockTree<Entry>.Diff(older1, _root, _order, new Sink(changes));
                return changes.Count == 0 ? [] : [.. changes];
            }

            /// <inheritdoc/>
            public override IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator() 
                => new PairEnumerator(new BlockTree<Entry>.Enumerator(_root));

            /// <inheritdoc/>
            public override IEnumerable<TKey> Keys => new KeyView(_root);

            /// <inheritdoc/>
            public override IEnumerable<TValue> Values => new ValueView(_root);

            internal int NodeCount => BlockTree<Entry>.CountNodes(_root);

            internal int SharedWith(Version other) 
                => BlockTree<Entry>.CountShared(_root, other?._root);

            internal void Check() 
                => BlockTree<Entry>.Check(_root, _order);

            internal Version Added(TKey key, TValue value)
            {
                var root = BlockTree<Entry>.Add(_root, new Entry(key, value), _order, out var added);
                if (!added)
                    return this;
                return new Version(root, _order, _owner);
            }

            internal Version Set(TKey key, TValue value, out TValue oldValue, out bool changed, out bool inserted)
            {
                var root = BlockTree<Entry>.Update(_root, new Entry(key, value), _order, default(ValueUpdate),
                    out var previous, out changed, out inserted);
                oldValue = inserted ? default : previous.Value;
                if (!changed)
                    return this;
                return new Version(root, _order, _owner);
            }

            internal Version Removed(TKey key)
            {
                var root = BlockTree<Entry>.Remove(_root, new Entry(key, default), _order, out var removed);
                if (!removed)
                    return this;
                if (root == null)
                    return new Version(null, _order, _owner);
                return new Version(root, _order, _owner);
            }

            readonly struct Sink(List<DictChange<TKey,TValue>> changes) : BlockTree<Entry>.IDiff
            {
                public void Added(Entry item)
                {
                    changes.Add(new DictChange<TKey,TValue>(ChangeKind.Added, item.Key, item.Value, default));
                }

                public void Removed(Entry item)
                {
                    changes.Add(new DictChange<TKey,TValue>(ChangeKind.Removed, item.Key, item.Value, default));
                }

                public void Matched(Entry older, Entry newer)
                {
                    if (!Equals(older.Value, newer.Value))
                        changes.Add(new DictChange<TKey,TValue>(ChangeKind.Updated, older.Key, newer.Value, older.Value));
                }
            }
        }

        sealed class PairEnumerator(BlockTree<Entry>.Enumerator inner) : IEnumerator<KeyValuePair<TKey, TValue>>
        {
            public KeyValuePair<TKey, TValue> Current
            {
                get
                {
                    var entry = inner.Current;
                    return new KeyValuePair<TKey, TValue>(entry.Key, entry.Value);
                }
            }

            object IEnumerator.Current => Current;

            public bool MoveNext() => inner.MoveNext();

            public void Reset() => inner.Reset();

            public void Dispose() => inner.Dispose();
        }

        sealed class KeyView(BlockTree<Entry>.Node root) : IEnumerable<TKey>
        {
            public IEnumerator<TKey> GetEnumerator() => new KeyEnumerator(new BlockTree<Entry>.Enumerator(root));

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        sealed class ValueView(BlockTree<Entry>.Node root) : IEnumerable<TValue>
        {
            public IEnumerator<TValue> GetEnumerator() => new ValueEnumerator(new BlockTree<Entry>.Enumerator(root));

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        sealed class KeyEnumerator(BlockTree<Entry>.Enumerator inner) : IEnumerator<TKey>
        {
            public TKey Current => inner.Current.Key;

            object IEnumerator.Current => Current;

            public bool MoveNext() => inner.MoveNext();

            public void Reset() => inner.Reset();

            public void Dispose() => inner.Dispose();
        }

        sealed class ValueEnumerator(BlockTree<Entry>.Enumerator inner) : IEnumerator<TValue>
        {
            public TValue Current => inner.Current.Value;

            object IEnumerator.Current => Current;

            public bool MoveNext() => inner.MoveNext();

            public void Reset() => inner.Reset();

            public void Dispose() => inner.Dispose();
        }
    }

}
