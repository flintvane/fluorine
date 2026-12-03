using System;
using System.Collections;
using System.Collections.Generic;

namespace Fluorine
{
    /// <summary>
    /// A sorted dictionary published as immutable versions.
    /// <see cref="Entries"/> subscribes to every change.
    /// <see cref="ContainsKey"/> subscribes only to that key's presence.
    /// <see cref="TryGetValue"/> and the indexer getter subscribe to that key's value.
    /// A version shares unchanged blocks with the version it was built from
    /// and does not point back at it, so a version nobody holds can be collected.
    /// Keys use <see cref="IComparer{T}"/>. Compare returning zero means the same key.
    /// Values use <see cref="object.Equals(object, object)"/>.
    /// Enumeration and <see cref="Version.Diff"/> run in comparer order.
    /// Comparison results must stay stable while a key is present.
    /// A null key is rejected. Replacing a value keeps the stored key instance.
    /// </summary>
    public sealed class ReactiveSortedDictionary<TKey, TValue> : Register, IReactiveDictionary<TKey, TValue>
    {
        const string MissingKeyMessage = "The given key was not present in the dictionary.";
        static readonly bool KeyCanBeNull = default(TKey) == null;

        readonly IComparer<TKey> _keys;
        private readonly object _syncRoot;
        readonly KeyOrder _order;
        readonly SortedDictionary<TKey, Slot> _slots;
        readonly Version _empty;
        Version _version;

        public ReactiveSortedDictionary()
            : this((IComparer<TKey>)null)
        {
        }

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

        protected override object SyncRoot => _syncRoot;

        public ReactiveSortedDictionary(IEnumerable<KeyValuePair<TKey, TValue>> items)
            : this(items, null)
        {
        }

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

        public IComparer<TKey> Comparer => _keys;

        IReactiveDictionaryVersion<TKey, TValue> IReactiveDictionary<TKey, TValue>.Entries => Entries;

        public Version Entries
        {
            get
            {
                RecordRead();
                lock (SyncRoot)
                    return _version;
            }
        }

        public int Count
        {
            get
            {
                RecordRead();
                lock (SyncRoot)
                    return _version.Count;
            }
        }

        public TValue this[TKey key]
        {
            get
            {
                if (!TryGetValue(key, out var value))
                    throw new KeyNotFoundException(MissingKeyMessage);
                return value;
            }
            set => SetValue(key, value);
        }

        public bool ContainsKey(TKey key)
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

        public bool TryGetValue(TKey key, out TValue value)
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

        public bool Add(TKey key, TValue value)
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

        public bool SetValue(TKey key, TValue value)
        {
            return SetValue(key, value, out _);
        }

        public bool SetValue(TKey key, TValue value, out TValue oldValue)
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

        public bool Remove(TKey key)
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

        /// <summary>
        /// Executes <paramref name="changes"/> as a recipe on this dictionary: every
        /// <see cref="ChangeKind.Removed"/> first, then every <see cref="ChangeKind.Added"/>,
        /// then every <see cref="ChangeKind.Updated"/>. Publishes one new <see cref="Version"/>
        /// when the contents change, and records no read. Returns true when the contents changed.
        /// A step that does not fit the current contents throws <see cref="ReactiveException"/>
        /// and leaves the dictionary unchanged.
        /// </summary>
        public bool Apply(IEnumerable<DictChange<TKey, TValue>> changes)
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

        public void Clear()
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

        public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator()
        {
            return Entries.GetEnumerator();
        }

        public IEnumerable<TKey> Keys => Entries.Keys;

        public IEnumerable<TValue> Values => Entries.Values;

        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }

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
        /// One published picture of the dictionary. Enumeration and <see cref="Diff"/>
        /// run in comparer order. Diff compares two pictures. It does not mark
        /// either of them as seen.
        /// </summary>
        public sealed class Version : IReactiveDictionaryVersion<TKey, TValue>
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

            public int Count => _root?.Count ?? 0;

            public TValue this[TKey key]
            {
                get
                {
                    if (!TryGetValue(key, out var value))
                        throw new KeyNotFoundException(MissingKeyMessage);
                    return value;
                }
            }

            public bool ContainsKey(TKey key)
            {
                RequireKey(key);
                return BlockTree<Entry>.TryGet(_root, new Entry(key, default), _order, out _);
            }

            public bool TryGetValue(TKey key, out TValue value)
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

            DictChange<TKey, TValue>[] IReactiveDictionaryVersion<TKey, TValue>.Diff(IReactiveDictionaryVersion<TKey, TValue> previous)
            {
                var older = previous as Version;
                if (previous != null && older == null)
                    throw new ReactiveException("Versions can only be compared if they come from the same dictionary.");
                return Diff(older);
            }

            public DictChange<TKey,TValue>[] Diff(Version previous)
            {
                if (previous != null && !ReferenceEquals(previous._owner, _owner))
                    throw new ReactiveException("Versions can only be compared if they come from the same dictionary.");
                var older = previous?._root;
                if (ReferenceEquals(_root, older))
                    return [];
                var changes = new List<DictChange<TKey,TValue>>();
                BlockTree<Entry>.Diff(older, _root, _order, new Sink(changes));
                return changes.Count == 0 ? [] : [.. changes];
            }

            public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator()
            {
                return new PairEnumerator(new BlockTree<Entry>.Enumerator(_root));
            }

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

            public IEnumerable<TKey> Keys => new KeyView(_root);

            public IEnumerable<TValue> Values => new ValueView(_root);

            internal int NodeCount => BlockTree<Entry>.CountNodes(_root);

            internal int SharedWith(Version other)
            {
                return BlockTree<Entry>.CountShared(_root, other?._root);
            }

            internal void Check()
            {
                BlockTree<Entry>.Check(_root, _order);
            }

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
