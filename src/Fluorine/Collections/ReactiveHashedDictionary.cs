using System;
using System.Collections;
using System.Collections.Generic;

namespace Fluorine
{
    /// <summary>
    /// The unordered <see cref="ReactiveDictionary{TKey,TValue}"/>: keys are matched with an equality comparer,
    /// using its <c>Equals</c> and <c>GetHashCode</c>. Create one with
    /// <see cref="ReactiveDictionary{TKey,TValue}.Create(IEqualityComparer{TKey})"/> or
    /// <see cref="ReactiveDictionary{TKey,TValue}.Create(bool)"/>.
    /// </summary>
    /// <remarks>
    /// <para>Enumeration order is not specified. A key's hash code must stay stable while the key is present.
    /// Values are compared with <see cref="object.Equals(object, object)"/>. A null key throws
    /// <see cref="ArgumentNullException"/>. Replacing a value keeps the stored key instance.</para>
    /// <para>All reading, writing and triggering rules are those of <see cref="ReactiveDictionary{TKey,TValue}"/>.
    /// A picture shares unchanged structure with the picture it was built from and does not point back at it, so
    /// a picture nobody holds can be collected. See semantics-cs.md 12.1–12.17.</para>
    /// </remarks>
    /// <typeparam name="TKey">The key type.</typeparam>
    /// <typeparam name="TValue">The value type.</typeparam>
    public sealed class ReactiveHashedDictionary<TKey, TValue> : ReactiveDictionary<TKey, TValue>
    {
        const string MissingKeyMessage = "The given key was not present in the dictionary.";
        static readonly bool KeyCanBeNull = default(TKey) == null;

        readonly IEqualityComparer<TKey> _comparer;
        private readonly object _syncRoot;
        readonly Dictionary<TKey, Slot> _slots;
        readonly Version _empty;
        Version _version;

        /// <summary>
        /// Creates an empty dictionary with <see cref="EqualityComparer{TKey}.Default"/>. <see cref="ReactiveDictionary{TKey,TValue}.Create(bool)"/>
        /// is the usual way to make a dictionary.
        /// </summary>
        public ReactiveHashedDictionary(): this((IEqualityComparer<TKey>)null)
        {
        }

        /// <summary>
        /// Creates an empty dictionary that matches keys with <paramref name="comparer"/>.
        /// </summary>
        /// <param name="comparer">The comparer for the keys. Null means <see cref="EqualityComparer{TKey}.Default"/>.</param>
        public ReactiveHashedDictionary(IEqualityComparer<TKey> comparer)
        {
            _comparer = comparer ?? EqualityComparer<TKey>.Default;
            _syncRoot = this;
            _empty = Version.CreateEmpty(_comparer, this);
            _version = _empty;
            _slots = new Dictionary<TKey, Slot>(_comparer);
        }

        // A collection that holds this dictionary shares its lock and listener list with it.
        internal ReactiveHashedDictionary(IEqualityComparer<TKey> comparer, object syncRoot)
            : this(comparer)
        {
            _syncRoot = syncRoot;
        }

        /// <inheritdoc/>
        protected override object SyncRoot => _syncRoot;

        /// <summary>
        /// Creates a dictionary that starts with the entries of <paramref name="items"/>, with <see cref="EqualityComparer{TKey}.Default"/>.
        /// Construction triggers nothing.
        /// </summary>
        /// <param name="items">The initial entries.</param>
        /// <exception cref="ArgumentNullException"><paramref name="items"/> is null, or one of its keys is null.</exception>
        public ReactiveHashedDictionary(IEnumerable<KeyValuePair<TKey, TValue>> items)
            : this(items, null)
        {
        }

        /// <summary>
        /// Creates a dictionary that starts with the entries of <paramref name="items"/>, matching
        /// keys with <paramref name="comparer"/>. Construction triggers nothing.
        /// </summary>
        /// <param name="items">The initial entries.</param>
        /// <param name="comparer">The comparer for the keys. Null means <see cref="EqualityComparer{TKey}.Default"/>.</param>
        /// <exception cref="ArgumentNullException"><paramref name="items"/> is null, or one of its keys is null.</exception>
        public ReactiveHashedDictionary(IEnumerable<KeyValuePair<TKey, TValue>> items, IEqualityComparer<TKey> comparer)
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

        /// <summary>The comparer that matches the keys of this dictionary.</summary>
        /// <remarks>See semantics-cs.md 12.2.</remarks>
        public IEqualityComparer<TKey> Comparer => _comparer;
        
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
        public override bool SetValue(TKey key, TValue value)
        {
            return SetValue(key, value, out _);
        }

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
                var next = current.Removed(key, out _, out var removed);
                if (!removed)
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
                        next = next.Removed(change.Key, out _, out _);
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
        public override IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator()
        {
            return Entries.GetEnumerator();
        }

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

        static void RequireKey(TKey key)
        {
            if (KeyCanBeNull && key == null)
                throw new ArgumentNullException(nameof(key));
        }

        static bool ValuesEqual(TValue left, TValue right)
        {
            return Equals(left, right);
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
            slot.Presence ??= new Presence(this, key);
            return slot.Presence;
        }

        ValueWatch GetOrCreateValue(TKey key)
        {
            var slot = GetOrCreateSlot(key);
            slot.Value ??= new ValueWatch(this, key);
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

        sealed class Presence(ReactiveHashedDictionary<TKey, TValue> owner, TKey key) : Register
        {
            int _listeners;

            public TKey Key { get; } = key;

            // Publication and the listener list share the dictionary lock.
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

        sealed class ValueWatch(ReactiveHashedDictionary<TKey, TValue> owner, TKey key) : Register
        {
            int _listeners;

            public TKey Key { get; } = key;

            // Publication and the listener list share the dictionary lock.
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

        /// <summary>
        /// The picture type of <see cref="ReactiveHashedDictionary{TKey,TValue}"/>, returned by <see cref="Entries"/> as a
        /// <see cref="DictionaryVersion{TKey,TValue}"/>.
        /// </summary>
        /// <remarks>
        /// It never changes and reads on it record nothing. Enumeration order is not specified.
        /// See semantics-cs.md 12.11–12.15.
        /// </remarks>
        public sealed class Version : DictionaryVersion<TKey, TValue>
        {
            readonly IEqualityComparer<TKey> _comparer;
            readonly Node _root;
            readonly ReactiveHashedDictionary<TKey, TValue> _owner;
            
            Version(Node root, int count, IEqualityComparer<TKey> comparer, ReactiveHashedDictionary<TKey, TValue> owner)
            {
                _root = root;
                Count = count;
                _comparer = comparer ?? EqualityComparer<TKey>.Default;
                _owner = owner;
            }

            internal static Version CreateEmpty(IEqualityComparer<TKey> comparer, ReactiveHashedDictionary<TKey, TValue> owner)
            {
                return new Version(null, 0, comparer, owner);
            }

            /// <inheritdoc/>
            public override int Count { get; }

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
                if (_root == null)
                    return false;
                return _root.Contains(_comparer.GetHashCode(key), key, 0, _comparer);
            }

            /// <inheritdoc/>
            public override bool TryGetValue(TKey key, out TValue value)
            {
                RequireKey(key);
                if (_root == null)
                {
                    value = default(TValue);
                    return false;
                }

                return _root.TryGet(_comparer.GetHashCode(key), key, 0, _comparer, out value);
            }
            
            /// <inheritdoc/>
            public override DictChange<TKey,TValue>[] Diff(DictionaryVersion<TKey, TValue> previous0)
            {
                var previous = previous0 as Version;
                if (previous0 != null && previous == null 
                    || previous != null && !ReferenceEquals(previous._owner, _owner))
                    throw new ReactiveException("Versions can only be compared if they come from the same dictionary.");
                var older = previous?._root;
                if (ReferenceEquals(_root, older))
                    return [];
                var changes = new List<DictChange<TKey,TValue>>();
                DiffNodes(older, _root, _comparer, changes);
                if (changes.Count == 0)
                    return [];
                return [.. changes];
            }

            /// <inheritdoc/>
            public override IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator() => _root == null ? Empty() : _root.GetEnumerator();

            static IEnumerator<KeyValuePair<TKey, TValue>> Empty()
            {
                yield break;
            }

            /// <inheritdoc/>
            public override IEnumerable<TKey> Keys => new KeyView(_root);
            /// <inheritdoc/>
            public override IEnumerable<TValue> Values => new ValueView(_root);

            internal Version Added(TKey key, TValue value)
            {
                var hash = _comparer.GetHashCode(key);
                if (_root == null)
                    return new Version(new Leaf(hash, key, value), 1, _comparer, _owner);
                var root = _root.Add(hash, key, value, 0, _comparer, out var added);
                if (!added)
                    return this;
                return new Version(root, Count + 1, _comparer, _owner);
            }

            internal Version Set(TKey key, TValue value, out TValue previous, out bool changed, out bool inserted)
            {
                var hash = _comparer.GetHashCode(key);
                if (_root == null)
                {
                    previous = default(TValue);
                    changed = true;
                    inserted = true;
                    return new Version(new Leaf(hash, key, value), 1, _comparer, _owner);
                }

                var root = _root.Set(hash, key, value, 0, _comparer, out previous, out changed, out inserted);
                if (!changed)
                    return this;
                return new Version(root, Count + (inserted ? 1 : 0), _comparer, _owner);
            }

            internal Version Removed(TKey key, out TValue removedValue, out bool removed)
            {
                if (_root == null)
                {
                    removedValue = default(TValue);
                    removed = false;
                    return this;
                }

                var hash = _comparer.GetHashCode(key);
                var root = _root.Remove(hash, key, 0, _comparer, out removed, out removedValue);
                if (!removed)
                    return this;
                if (root == null)
                    return new Version(null, 0, _comparer, _owner);
                return new Version(root, Count - 1, _comparer, _owner);
            }

            static void DiffNodes(Node older, Node newer, IEqualityComparer<TKey> comparer, List<DictChange<TKey,TValue>> changes)
            {
                if (ReferenceEquals(older, newer))
                    return;
                if (older is Branch oldBranch && newer is Branch newBranch)
                {
                    for (var i = 0; i < 32; i++)
                    {
                        var bit = 1u << i;
                        var inOld = (oldBranch.Bitmap & bit) != 0;
                        var inNew = (newBranch.Bitmap & bit) != 0;
                        if (!inOld && !inNew)
                            continue;
                        var oldChild = inOld ? oldBranch.Children[oldBranch.Slot(bit)] : null;
                        var newChild = inNew ? newBranch.Children[newBranch.Slot(bit)] : null;
                        DiffNodes(oldChild, newChild, comparer, changes);
                    }

                    return;
                }

                var oldItems = new List<KeyValuePair<TKey, TValue>>();
                var newItems = new List<KeyValuePair<TKey, TValue>>();
                if (older != null) oldItems.AddRange(older);
                if (newer != null) newItems.AddRange(newer);
                var newerHas = new Dictionary<TKey, TValue>(comparer);
                var olderHas = new Dictionary<TKey, TValue>(comparer);
                for (var i = 0; i < newItems.Count; i++)
                    newerHas[newItems[i].Key] = newItems[i].Value;
                for (var i = 0; i < oldItems.Count; i++)
                {
                    var key = oldItems[i].Key;
                    var value = oldItems[i].Value;
                    olderHas[key] = value;
                    if (!newerHas.TryGetValue(key, out var newValue))
                        changes.Add(new DictChange<TKey,TValue>(ChangeKind.Removed, key, value, default(TValue)));
                    else if (!ValuesEqual(value, newValue))
                        changes.Add(new DictChange<TKey,TValue>(ChangeKind.Updated, key, newValue, value));
                }

                for (var i = 0; i < newItems.Count; i++)
                {
                    if (!olderHas.ContainsKey(newItems[i].Key))
                        changes.Add(new DictChange<TKey,TValue>(ChangeKind.Added, newItems[i].Key, newItems[i].Value, default(TValue)));
                }
            }
        }

        abstract class Node : IEnumerable<KeyValuePair<TKey, TValue>>
        {
            public abstract bool Contains(int hash, TKey key, int shift, IEqualityComparer<TKey> comparer);
            public abstract bool TryGet(int hash, TKey key, int shift, IEqualityComparer<TKey> comparer, out TValue value);
            public abstract Node Add(int hash, TKey key, TValue value, int shift, IEqualityComparer<TKey> comparer, out bool added);
            public abstract Node Set(int hash, TKey key, TValue value, int shift, IEqualityComparer<TKey> comparer, out TValue previous, out bool changed, out bool inserted);
            public abstract Node Remove(int hash, TKey key, int shift, IEqualityComparer<TKey> comparer, out bool removed, out TValue removedValue);

            protected static int Index(int hash, int shift) 
                => (int)(((uint)hash >> shift) & 31);

            protected static uint Bit(int hash, int shift) 
                => 1u << Index(hash, shift);

            protected static int PopCount(uint value)
            {
                var count = 0;
                while (value != 0)
                {
                    value &= value - 1;
                    count++;
                }

                return count;
            }

            protected static Node Join(int hashA, Node a, int hashB, Node b, int shift, IEqualityComparer<TKey> comparer)
            {
                if (hashA == hashB)
                    throw new InvalidOperationException("Cannot join similar hashes");
                if (shift > 30)
                    throw new InvalidOperationException("Hash trie could not place two different hashes.");
                var ia = Index(hashA, shift);
                var ib = Index(hashB, shift);
                if (ia != ib)
                {
                    var bitmap = (1u << ia) | (1u << ib);
                    var children = ia < ib ? new[] { a, b } : new[] { b, a };
                    return new Branch(bitmap, children);
                }

                var child = Join(hashA, a, hashB, b, shift + 5, comparer);
                return new Branch(1u << ia, [child]);
            }

            internal sealed class Enumerator : IEnumerator<KeyValuePair<TKey, TValue>>
            {
                // 32-bit hash, 5 bits per level: at most 7 branch levels, plus the root slot.
                const int MaxDepth = 8;
                readonly Node[][] _nodes = new Node[MaxDepth][];
                readonly int[] _next = new int[MaxDepth];
                int _depth;
                KeyValuePair<TKey, TValue>[] _collision;
                int _collisionNext;

                public Enumerator(Node root)
                {
                    _nodes[0] = [root];
                }

                public KeyValuePair<TKey, TValue> Current { get; private set; }
                object IEnumerator.Current => Current;

                public bool MoveNext()
                {
                    if (_collision != null)
                    {
                        if (_collisionNext < _collision.Length)
                        {
                            Current = _collision[_collisionNext++];
                            return true;
                        }
                        _collision = null;
                    }

                    while (_depth >= 0)
                    {
                        var nodes = _nodes[_depth];
                        if (_next[_depth] == nodes.Length)
                        {
                            _depth--;
                            continue;
                        }

                        switch (nodes[_next[_depth]++])
                        {
                            case Leaf leaf:
                                Current = Pair(leaf.Key, leaf.Value);
                                return true;
                            case Collision collision:
                                _collision = collision.Items;
                                _collisionNext = 1;
                                Current = collision.Items[0];
                                return true;
                            case Branch branch:
                                _depth++;
                                _nodes[_depth] = branch.Children;
                                _next[_depth] = 0;
                                break;
                        }
                    }

                    return false;
                }

                public void Reset()
                {
                    _depth = 0;
                    _next[0] = 0;
                    _collision = null;
                }

                public void Dispose()
                {
                }
            }

            public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator() => new Enumerator(this);
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        sealed class Leaf(int hash, TKey key, TValue value) : Node
        {
            public int Hash { get; } = hash;
            public TKey Key { get; } = key;
            public TValue Value { get; } = value;

            public override bool Contains(int hash, TKey key, int shift, IEqualityComparer<TKey> comparer)
            {
                return Hash == hash && comparer.Equals(Key, key);
            }

            public override bool TryGet(int hash, TKey key, int shift, IEqualityComparer<TKey> comparer,
                out TValue value)
            {
                if (Hash == hash && comparer.Equals(Key, key))
                {
                    value = Value;
                    return true;
                }

                value = default;
                return false;
            }

            public override Node Add(int hash, TKey key, TValue value, int shift, IEqualityComparer<TKey> comparer,
                out bool added)
            {
                if (Hash == hash && comparer.Equals(Key, key))
                {
                    added = false;
                    return this;
                }

                added = true;
                if (Hash == hash)
                    return new Collision(hash, [Pair(Key, Value), Pair(key, value)]);
                return Join(Hash, this, hash, new Leaf(hash, key, value), shift, comparer);
            }

            public override Node Set(int hash, TKey key, TValue value, int shift, IEqualityComparer<TKey> comparer,
                out TValue previous, out bool changed, out bool inserted)
            {
                if (Hash == hash && comparer.Equals(Key, key))
                {
                    previous = Value;
                    inserted = false;
                    if (ValuesEqual(Value, value))
                    {
                        changed = false;
                        return this;
                    }

                    changed = true;
                    return new Leaf(hash, Key, value);
                }

                previous = default(TValue);
                changed = true;
                inserted = true;
                if (Hash == hash)
                    return new Collision(hash, [Pair(Key, Value), Pair(key, value)]);
                return Join(Hash, this, hash, new Leaf(hash, key, value), shift, comparer);
            }

            public override Node Remove(int hash, TKey key, int shift, IEqualityComparer<TKey> comparer,
                out bool removed, out TValue removedValue)
            {
                if (Hash == hash && comparer.Equals(Key, key))
                {
                    removed = true;
                    removedValue = Value;
                    return null;
                }

                removed = false;
                removedValue = default(TValue);
                return this;
            }
            
            public override int GetHashCode()
            {
                unchecked
                {
                    var hashCode = Hash;
                    hashCode = (hashCode * 397) ^ EqualityComparer<TKey>.Default.GetHashCode(Key);
                    hashCode = (hashCode * 397) ^ EqualityComparer<TValue>.Default.GetHashCode(Value);
                    return hashCode;
                }
            }
        }

        sealed class Collision(int hash, KeyValuePair<TKey, TValue>[] items) : Node
        {
            public int Hash { get; } = hash;
            public KeyValuePair<TKey, TValue>[] Items { get; } = items;

            public override bool Contains(int hash, TKey key, int shift, IEqualityComparer<TKey> comparer) 
                => IndexOf(hash, key, comparer) >= 0;

            public override bool TryGet(int hash, TKey key, int shift, IEqualityComparer<TKey> comparer,
                out TValue value)
            {
                var index = IndexOf(hash, key, comparer);
                if (index >= 0)
                {
                    value = Items[index].Value;
                    return true;
                }

                value = default(TValue);
                return false;
            }

            public override Node Add(int hash, TKey key, TValue value, int shift, IEqualityComparer<TKey> comparer,
                out bool added)
            {
                if (Hash != hash)
                {
                    added = true;
                    return Join(Hash, this, hash, new Leaf(hash, key, value), shift, comparer);
                }

                if (IndexOf(hash, key, comparer) >= 0)
                {
                    added = false;
                    return this;
                }

                added = true;
                var next = new KeyValuePair<TKey, TValue>[Items.Length + 1];
                Array.Copy(Items, next, Items.Length);
                next[Items.Length] = Pair(key, value);
                return new Collision(Hash, next);
            }

            public override Node Set(int hash, TKey key, TValue value, int shift, IEqualityComparer<TKey> comparer, out TValue previous, out bool changed, out bool inserted)
            {
                if (Hash != hash)
                {
                    previous = default(TValue);
                    changed = true;
                    inserted = true;
                    return Join(Hash, this, hash, new Leaf(hash, key, value), shift, comparer);
                }

                var index = IndexOf(hash, key, comparer);
                if (index >= 0)
                {
                    previous = Items[index].Value;
                    inserted = false;
                    if (ValuesEqual(previous, value))
                    {
                        changed = false;
                        return this;
                    }

                    changed = true;
                    var replaced = (KeyValuePair<TKey, TValue>[])Items.Clone();
                    replaced[index] = Pair(Items[index].Key, value);
                    return new Collision(Hash, replaced);
                }

                previous = default(TValue);
                changed = true;
                inserted = true;
                var next = new KeyValuePair<TKey, TValue>[Items.Length + 1];
                Array.Copy(Items, next, Items.Length);
                next[Items.Length] = Pair(key, value);
                return new Collision(Hash, next);
            }

            public override Node Remove(int hash, TKey key, int shift, IEqualityComparer<TKey> comparer, out bool removed, out TValue removedValue)
            {
                var index = IndexOf(hash, key, comparer);
                if (index < 0)
                {
                    removed = false;
                    removedValue = default(TValue);
                    return this;
                }

                removed = true;
                removedValue = Items[index].Value;
                if (Items.Length == 1)
                    return null;
                if (Items.Length == 2)
                {
                    var kept = Items[index == 0 ? 1 : 0];
                    return new Leaf(Hash, kept.Key, kept.Value);
                }

                var next = new KeyValuePair<TKey, TValue>[Items.Length - 1];
                Array.Copy(Items, 0, next, 0, index);
                Array.Copy(Items, index + 1, next, index, Items.Length - index - 1);
                return new Collision(Hash, next);
            }

            int IndexOf(int hash, TKey key, IEqualityComparer<TKey> comparer)
            {
                if (Hash != hash)
                    return -1;
                for (var i = 0; i < Items.Length; i++)
                {
                    if (comparer.Equals(Items[i].Key, key))
                        return i;
                }

                return -1;
            }
        }

        sealed class Branch(uint bitmap, Node[] children) : Node
        {
            public uint Bitmap { get; } = bitmap;
            public Node[] Children { get; } = children;

            public int Slot(uint bit)
            {
                return PopCount(Bitmap & (bit - 1));
            }

            public override bool Contains(int hash, TKey key, int shift, IEqualityComparer<TKey> comparer)
            {
                var bit = Bit(hash, shift);
                if ((Bitmap & bit) == 0)
                    return false;
                return Children[Slot(bit)].Contains(hash, key, shift + 5, comparer);
            }

            public override bool TryGet(int hash, TKey key, int shift, IEqualityComparer<TKey> comparer, out TValue value)
            {
                var bit = Bit(hash, shift);
                if ((Bitmap & bit) == 0)
                {
                    value = default(TValue);
                    return false;
                }

                return Children[Slot(bit)].TryGet(hash, key, shift + 5, comparer, out value);
            }

            public override Node Add(int hash, TKey key, TValue value, int shift, IEqualityComparer<TKey> comparer, out bool added)
            {
                var bit = Bit(hash, shift);
                if ((Bitmap & bit) == 0)
                {
                    added = true;
                    var index = Slot(bit);
                    var next = new Node[Children.Length + 1];
                    Array.Copy(Children, 0, next, 0, index);
                    next[index] = new Leaf(hash, key, value);
                    Array.Copy(Children, index, next, index + 1, Children.Length - index);
                    return new Branch(Bitmap | bit, next);
                }

                var slot = Slot(bit);
                var updated = Children[slot].Add(hash, key, value, shift + 5, comparer, out added);
                if (ReferenceEquals(updated, Children[slot]))
                    return this;
                var replaced = (Node[])Children.Clone();
                replaced[slot] = updated;
                return new Branch(Bitmap, replaced);
            }

            public override Node Set(int hash, TKey key, TValue value, int shift, IEqualityComparer<TKey> comparer, out TValue previous, out bool changed, out bool inserted)
            {
                var bit = Bit(hash, shift);
                if ((Bitmap & bit) == 0)
                {
                    previous = default(TValue);
                    changed = true;
                    inserted = true;
                    var index = Slot(bit);
                    var next = new Node[Children.Length + 1];
                    Array.Copy(Children, 0, next, 0, index);
                    next[index] = new Leaf(hash, key, value);
                    Array.Copy(Children, index, next, index + 1, Children.Length - index);
                    return new Branch(Bitmap | bit, next);
                }

                var slot = Slot(bit);
                var updated = Children[slot].Set(hash, key, value, shift + 5, comparer, out previous, out changed, out inserted);
                if (!changed || ReferenceEquals(updated, Children[slot]))
                    return this;
                var replaced = (Node[])Children.Clone();
                replaced[slot] = updated;
                return new Branch(Bitmap, replaced);
            }

            public override Node Remove(int hash, TKey key, int shift, IEqualityComparer<TKey> comparer, out bool removed, out TValue removedValue)
            {
                var bit = Bit(hash, shift);
                if ((Bitmap & bit) == 0)
                {
                    removed = false;
                    removedValue = default(TValue);
                    return this;
                }

                var slot = Slot(bit);
                var updated = Children[slot].Remove(hash, key, shift + 5, comparer, out removed, out removedValue);
                if (!removed || ReferenceEquals(updated, Children[slot]))
                    return this;
                if (updated == null)
                {
                    if (Children.Length == 1)
                        return null;
                    var next = new Node[Children.Length - 1];
                    Array.Copy(Children, 0, next, 0, slot);
                    Array.Copy(Children, slot + 1, next, slot, Children.Length - slot - 1);
                    return Collapse(new Branch(Bitmap ^ bit, next));
                }

                if (Children.Length == 1 && !(updated is Branch))
                    return updated;
                var replaced = (Node[])Children.Clone();
                replaced[slot] = updated;
                return new Branch(Bitmap, replaced);
            }

            static Node Collapse(Branch branch)
            {
                if (branch.Children.Length == 1 && !(branch.Children[0] is Branch))
                    return branch.Children[0];
                return branch;
            }
        }

        sealed class KeyView(Node root) : IEnumerable<TKey>
        {
            public IEnumerator<TKey> GetEnumerator() => root == null
                ? ((IEnumerable<TKey>)[]).GetEnumerator()
                : new KeyEnumerator(new Node.Enumerator(root));

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        sealed class ValueView(Node root) : IEnumerable<TValue>
        {
            public IEnumerator<TValue> GetEnumerator() => root == null
                ? ((IEnumerable<TValue>)[]).GetEnumerator()
                : new ValueEnumerator(new Node.Enumerator(root));

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        sealed class KeyEnumerator(Node.Enumerator inner) : IEnumerator<TKey>
        {
            public TKey Current => inner.Current.Key;
            object IEnumerator.Current => Current;
            public bool MoveNext() => inner.MoveNext();
            public void Reset() => inner.Reset();
            public void Dispose() { }
        }

        sealed class ValueEnumerator(Node.Enumerator inner) : IEnumerator<TValue>
        {
            public TValue Current => inner.Current.Value;
            object IEnumerator.Current => Current;
            public bool MoveNext() => inner.MoveNext();
            public void Reset() => inner.Reset();
            public void Dispose() { }
        }

        static KeyValuePair<TKey, TValue> Pair(TKey key, TValue value) => new(key, value);
    }
}