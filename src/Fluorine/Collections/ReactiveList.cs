using System;
using System.Collections;
using System.Collections.Generic;

namespace Fluorine
{
    /// <summary>
    /// A reactive variable-length sequence. Reactions can depend on one position through the indexer, on whether a
    /// value occurs through <see cref="Contains"/>, or on the whole list through <see cref="Value"/>; every change
    /// publishes an immutable picture.
    /// </summary>
    /// <remarks>
    /// <para><see cref="Add"/> appends; <see cref="Insert"/> and <see cref="RemoveAt"/> shift later positions. A
    /// position watch follows the index, not the element that moved: an insert or removal triggers a watched index
    /// at or after the edit only when the value now at that index differs, including when the position becomes
    /// present or absent. <see cref="Value"/>, <see cref="Count"/>, <see cref="IndexOf"/> and enumeration record a
    /// read on the whole list. Values are compared with <see cref="object.Equals(object, object)"/>; an equal write
    /// stores nothing and triggers nothing.</para>
    /// <para>Reading and writing can be done from any thread, and creating a list needs no scheduler. A picture
    /// shares unchanged blocks with the picture it was built from and keeps no older picture alive.
    /// See semantics-cs.md 12.31–12.33.</para>
    /// </remarks>
    /// <typeparam name="T">The element type.</typeparam>
    /// <example>
    /// <code>
    /// var lines = new ReactiveList&lt;string&gt;();
    /// reactor.Add(() =&gt; header.Text = lines.Count &gt; 0 ? lines[0] : "(empty)");
    /// lines.Add("first");
    /// lines.Insert(0, "zeroth");    // position 0 changed: the reaction runs again
    /// </code>
    /// </example>
    public sealed class ReactiveList<T> : Register, IEnumerable<T>
    {
        readonly Dictionary<T, int> _counts = new Dictionary<T, int>(ObjectEquals.Instance);
        readonly Dictionary<T, Presence> _presences = new Dictionary<T, Presence>(ObjectEquals.Instance);
        readonly Dictionary<int, IndexWatch> _indexes = new Dictionary<int, IndexWatch>();
        readonly bool _allowsNull = default(T) == null;
        readonly Version _empty;
        Version _version;
        int _nullCount;
        Presence _nullPresence;

        /// <summary>Creates an empty list.</summary>
        public ReactiveList()
        {
            _empty = Version.CreateEmpty();
            _version = _empty;
        }

        /// <summary>
        /// Creates a list that holds <paramref name="items"/> in order. Construction triggers nothing.
        /// </summary>
        /// <param name="items">The initial contents.</param>
        /// <exception cref="ArgumentNullException"><paramref name="items"/> is null.</exception>
        public ReactiveList(IEnumerable<T> items)
            : this()
        {
            if (items == null)
                throw new ArgumentNullException(nameof(items));
            var buffer = new List<T>();
            foreach (var item in items)
            {
                buffer.Add(item);
                NoteAdded(item, out _);
            }

            _version = buffer.Count == 0 ? _empty : Version.FromItems([.. buffer]);
        }

        /// <summary>
        /// The current picture of the list. Read it to enumerate the elements, or keep it to <c>Diff</c> against later.
        /// </summary>
        /// <remarks>Records a read on the whole list: every write that changes the picture triggers the reaction.
        /// See semantics-cs.md 12.31 and 12.32.</remarks>
        public Version Value
        {
            get
            {
                RecordRead();
                lock (this)
                    return _version;
            }
        }

        /// <summary>The number of elements.</summary>
        /// <remarks>Records a read on the whole list. See semantics-cs.md 12.32.</remarks>
        public int Count
        {
            get
            {
                RecordRead();
                lock (this)
                    return _version.Count;
            }
        }

        /// <summary>
        /// Gets or replaces the value at position <paramref name="index"/>. Reading it inside a reaction subscribes to
        /// that position.
        /// </summary>
        /// <remarks>
        /// The getter records a read on that position and then, when the position is past the end, throws; a later
        /// write triggers the reaction when a value appears at that position or changes there. The watch follows the
        /// index, not the element. The setter writes like <see cref="SetValue(int, T)"/>. See semantics-cs.md 12.31 and 12.32.
        /// </remarks>
        /// <param name="index">The position.</param>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative (nothing is recorded), or
        /// past the end (after recording the read; for a write, nothing is written).</exception>
        public T this[int index]
        {
            get
            {
                if (index < 0)
                    throw new ArgumentOutOfRangeException(nameof(index));
                if (!Reaction.IsRecording)
                {
                    lock (this)
                    {
                        if ((uint)index >= (uint)_version.Count)
                            throw new ArgumentOutOfRangeException(nameof(index));
                        return _version[index];
                    }
                }

                // Subscribe before reading, and keep that pair atomic with publication.
                lock (this)
                {
                    GetOrCreateIndex(index).RecordRead();
                    if ((uint)index >= (uint)_version.Count)
                        throw new ArgumentOutOfRangeException(nameof(index));
                    return _version[index];
                }
            }
            set => SetValue(index, value);
        }

        /// <summary>
        /// Tells whether <paramref name="item"/> occurs in the list at least once. Inside a reaction, this subscribes to
        /// whether that value occurs.
        /// </summary>
        /// <remarks>
        /// The reaction is triggered when the number of matches goes from zero to one or from one to zero, including
        /// through <see cref="Clear"/>. A further copy, or removing one copy while another remains, does not trigger it.
        /// Matching uses <see cref="object.Equals(object, object)"/>; <see cref="object.GetHashCode"/> must agree with it
        /// and stay stable while the value is present. See semantics-cs.md 12.33.
        /// </remarks>
        /// <param name="item">The value to look for.</param>
        /// <returns>True when the value occurs at least once.</returns>
        public bool Contains(T item)
        {
            if (!Reaction.IsRecording)
            {
                lock (this)
                    return CountOf(item) > 0;
            }

            lock (this)
            {
                GetOrCreatePresence(item).RecordRead();
                return CountOf(item) > 0;
            }
        }

        /// <summary>
        /// Returns the first position whose value <see cref="object.Equals(object, object)"/> accepts.
        /// </summary>
        /// <remarks>Records a read on the whole list. See semantics-cs.md 12.32.</remarks>
        /// <param name="item">The value to look for.</param>
        /// <returns>The first matching index, or -1.</returns>
        public int IndexOf(T item)
        {
            return Value.IndexOf(item);
        }

        /// <summary>Appends <paramref name="item"/> at the end.</summary>
        /// <remarks>Records no read. See semantics-cs.md 12.31.</remarks>
        /// <param name="item">The element to append.</param>
        public void Add(T item)
        {
            while (true)
            {
                Version current;
                lock (this)
                    current = _version;
                var next = current.Inserted(current.Count, item);
                if (PublishInsert(current, next, current.Count, item))
                    return;
            }
        }

        /// <summary>
        /// Inserts <paramref name="item"/> at <paramref name="index"/> and shifts later positions.
        /// </summary>
        /// <remarks>
        /// Watched positions at or after <paramref name="index"/> are triggered when their value now differs; earlier
        /// positions are not. Records no read. See semantics-cs.md 12.31 and 12.32.
        /// </remarks>
        /// <param name="index">The position, from 0 to <see cref="Count"/>; <see cref="Count"/> appends.</param>
        /// <param name="item">The element to insert.</param>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is below zero or above <see cref="Count"/>.</exception>
        public void Insert(int index, T item)
        {
            while (true)
            {
                Version current;
                lock (this)
                    current = _version;
                if ((uint)index > (uint)current.Count)
                    throw new ArgumentOutOfRangeException(nameof(index));
                var next = current.Inserted(index, item);
                if (PublishInsert(current, next, index, item))
                    return;
            }
        }

        /// <summary>
        /// Removes the first element that <see cref="object.Equals(object, object)"/> accepts, and shifts later positions.
        /// </summary>
        /// <remarks>Records no read. See semantics-cs.md 12.31 and 12.32.</remarks>
        /// <param name="item">The value to remove.</param>
        /// <returns>True when an element was removed; false when there is none.</returns>
        public bool Remove(T item)
        {
            while (true)
            {
                Version current;
                lock (this)
                    current = _version;
                var index = current.IndexOf(item);
                if (index < 0)
                {
                    if (Still(current))
                        return false;
                    continue;
                }

                var stored = current[index];
                var next = current.RemovedAt(index);
                if (next.Count == 0)
                    next = _empty;
                if (PublishRemove(current, next, index, stored))
                    return true;
            }
        }

        /// <summary>
        /// Removes the element at <paramref name="index"/> and shifts later positions.
        /// </summary>
        /// <remarks>
        /// Watched positions at or after <paramref name="index"/> are triggered when their value now differs, including
        /// the position that becomes absent at the end. Records no read. See semantics-cs.md 12.31 and 12.32.
        /// </remarks>
        /// <param name="index">The position to remove.</param>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the list.</exception>
        public void RemoveAt(int index)
        {
            while (true)
            {
                Version current;
                lock (this)
                    current = _version;
                if ((uint)index >= (uint)current.Count)
                    throw new ArgumentOutOfRangeException(nameof(index));
                var stored = current[index];
                var next = current.RemovedAt(index);
                if (next.Count == 0)
                    next = _empty;
                if (PublishRemove(current, next, index, stored))
                    return;
            }
        }

        /// <summary>
        /// Replaces the value at <paramref name="index"/>, and tells whether the picture changed.
        /// </summary>
        /// <remarks>
        /// An equal value stores nothing, publishes nothing and triggers nothing, and the stored instance stays.
        /// An index outside the list throws and publishes nothing. Records no read. See semantics-cs.md 12.29 and 12.31.
        /// </remarks>
        /// <param name="index">The position to write.</param>
        /// <param name="value">The value to store.</param>
        /// <returns>True when the picture changed.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the list.</exception>
        public bool SetValue(int index, T value)
        {
            return SetValue(index, value, out _);
        }

        /// <summary>
        /// Writes like <see cref="SetValue(int, T)"/>, and hands back the value it replaced, for example to dispose it.
        /// </summary>
        /// <remarks>
        /// <paramref name="oldValue"/> is read without recording: use it to release the old value, not for control flow
        /// in a reaction. When the equality check throws, <paramref name="oldValue"/> is the stored value and nothing is
        /// stored or triggered. See semantics-cs.md 12.29.
        /// </remarks>
        /// <param name="index">The position to write.</param>
        /// <param name="value">The value to store.</param>
        /// <param name="oldValue">The value stored before the call.</param>
        /// <returns>True when the picture changed.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the list.</exception>
        public bool SetValue(int index, T value, out T oldValue)
        {
            while (true)
            {
                Version current;
                lock (this)
                    current = _version;
                if ((uint)index >= (uint)current.Count)
                    throw new ArgumentOutOfRangeException(nameof(index));
                var next = current.Set(index, value, out oldValue, out var changed);
                if (!changed)
                {
                    if (Still(current))
                        return false;
                    continue;
                }

                if (PublishSet(current, next, index, oldValue, value))
                    return true;
            }
        }

        /// <summary>Removes every element.</summary>
        /// <remarks>
        /// It triggers whole-list reads, watched positions that held a value, and presence reads of values that were
        /// there. On an empty list it triggers nothing. Records no read. See semantics-cs.md 12.31 and 12.33.
        /// </remarks>
        public void Clear()
        {
            Version previous;
            IndexWatch[] indexes;
            Presence[] presences;
            lock (this)
            {
                previous = _version;
                if (previous.Count == 0)
                    return;
                indexes = WatchesBefore(previous.Count);
                presences = SnapshotPresences();
                _version = _empty;
                _counts.Clear();
                _nullCount = 0;
            }

            TriggerReactions();
            for (var i = 0; i < indexes.Length; i++)
                indexes[i].TriggerReactions();
            for (var i = 0; i < presences.Length; i++)
            {
                if (previous.Contains(presences[i].Item))
                    presences[i].TriggerReactions();
            }
        }

        /// <summary>Enumerates the current picture, <see cref="Value"/>, in index order.</summary>
        /// <remarks>Records a read on the whole list. See semantics-cs.md 12.32.</remarks>
        /// <returns>An enumerator over the current elements.</returns>
        public IEnumerator<T> GetEnumerator() => Value.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        internal int WatchedIndexes
        {
            get
            {
                lock (this)
                    return _indexes.Count;
            }
        }

        internal int WatchedPresences
        {
            get
            {
                lock (this)
                    return _presences.Count + (_nullPresence == null ? 0 : 1);
            }
        }

        internal void CheckInvariants()
        {
            lock (this)
            {
                _version.CheckTree();
                var expected = new Dictionary<T, int>(ObjectEquals.Instance);
                var nulls = 0;
                foreach (var item in _version)
                {
                    if (IsNull(item))
                    {
                        nulls++;
                        continue;
                    }

                    expected.TryGetValue(item, out var count);
                    expected[item] = count + 1;
                }

                if (nulls != _nullCount || expected.Count != _counts.Count)
                    throw new InvalidOperationException("Presence counts do not match the picture.");
                foreach (var pair in expected)
                {
                    if (!_counts.TryGetValue(pair.Key, out var count) || count != pair.Value)
                        throw new InvalidOperationException("Presence counts do not match the picture.");
                }
            }
        }

        bool IsNull(T item)
        {
            return _allowsNull && item == null;
        }

        int CountOf(T item)
        {
            if (IsNull(item))
                return _nullCount;
            return _counts.TryGetValue(item, out var count) ? count : 0;
        }

        bool Still(Version current)
        {
            lock (this)
                return ReferenceEquals(_version, current);
        }

        bool PublishInsert(Version current, Version next, int index, T item)
        {
            Presence presence;
            bool presenceChanged;
            IndexWatch[] watches;
            lock (this)
            {
                if (!ReferenceEquals(_version, current))
                    return false;
                presenceChanged = NoteAdded(item, out presence);
                _version = next;
                watches = WatchesFrom(index);
            }

            TriggerReactions();
            if (presenceChanged && presence != null)
                presence.TriggerReactions();
            TriggerWhereChanged(current, next, watches);
            return true;
        }

        bool PublishRemove(Version current, Version next, int index, T item)
        {
            Presence presence;
            bool presenceChanged;
            IndexWatch[] watches;
            lock (this)
            {
                if (!ReferenceEquals(_version, current))
                    return false;
                presenceChanged = NoteRemoved(item, out presence);
                _version = next;
                watches = WatchesFrom(index);
            }

            TriggerReactions();
            if (presenceChanged && presence != null)
                presence.TriggerReactions();
            TriggerWhereChanged(current, next, watches);
            return true;
        }

        bool PublishSet(Version current, Version next, int index, T previous, T value)
        {
            Presence removedPresence;
            Presence addedPresence;
            bool removedChanged;
            bool addedChanged;
            IndexWatch watch;
            lock (this)
            {
                if (!ReferenceEquals(_version, current))
                    return false;
                ReplaceCounts(previous, value, out removedPresence, out removedChanged, out addedPresence, out addedChanged);
                _version = next;
                _indexes.TryGetValue(index, out watch);
            }

            TriggerReactions();
            if (watch != null)
                watch.TriggerReactions();
            if (removedChanged && removedPresence != null)
                removedPresence.TriggerReactions();
            if (addedChanged && addedPresence != null)
                addedPresence.TriggerReactions();
            return true;
        }

        static void TriggerWhereChanged(Version older, Version newer, IndexWatch[] watches)
        {
            for (var i = 0; i < watches.Length; i++)
            {
                if (!SameSlot(older, newer, watches[i].Index))
                    watches[i].TriggerReactions();
            }
        }

        static bool SameSlot(Version older, Version newer, int index)
        {
            var inOld = older != null && (uint)index < (uint)older.Count;
            var inNew = newer != null && (uint)index < (uint)newer.Count;
            if (inOld != inNew)
                return false;
            if (!inOld)
                return true;
            return Equals(older[index], newer[index]);
        }

        bool NoteAdded(T item, out Presence presence)
        {
            presence = null;
            if (IsNull(item))
            {
                if (_nullCount == 0)
                {
                    _nullCount = 1;
                    presence = _nullPresence;
                    return true;
                }

                _nullCount++;
                return false;
            }

            if (_counts.TryGetValue(item, out var count))
            {
                _counts[item] = count + 1;
                return false;
            }

            _counts.Add(item, 1);
            _presences.TryGetValue(item, out presence);
            return true;
        }

        bool NoteRemoved(T item, out Presence presence)
        {
            presence = null;
            if (IsNull(item))
            {
                if (_nullCount == 0)
                    throw new InvalidOperationException("The list lost count of a removed value.");
                presence = _nullPresence;
                if (_nullCount == 1)
                {
                    _nullCount = 0;
                    return true;
                }

                _nullCount--;
                return false;
            }

            if (!_counts.TryGetValue(item, out var count))
                throw new InvalidOperationException("The list lost count of a removed value.");
            _presences.TryGetValue(item, out presence);
            if (count == 1)
            {
                _counts.Remove(item);
                return true;
            }

            _counts[item] = count - 1;
            return false;
        }

        void ReplaceCounts(T previous, T value, out Presence removedPresence, out bool removedChanged,
            out Presence addedPresence, out bool addedChanged)
        {
            if (IsNull(previous) || IsNull(value))
            {
                removedChanged = NoteRemoved(previous, out removedPresence);
                addedChanged = NoteAdded(value, out addedPresence);
                return;
            }

            if (!_counts.TryGetValue(previous, out var oldCount))
                throw new InvalidOperationException("The list lost count of a replaced value.");
            _counts.TryGetValue(value, out var newCount);
            _presences.TryGetValue(previous, out removedPresence);
            _presences.TryGetValue(value, out addedPresence);
            if (oldCount == 1)
                _counts.Remove(previous);
            else
                _counts[previous] = oldCount - 1;
            if (newCount == 0)
                _counts.Add(value, 1);
            else
                _counts[value] = newCount + 1;
            removedChanged = oldCount == 1;
            addedChanged = newCount == 0;
        }

        IndexWatch[] WatchesFrom(int index)
        {
            var matches = new List<IndexWatch>();
            foreach (var watch in _indexes.Values)
            {
                if (watch.Index >= index)
                    matches.Add(watch);
            }

            return [.. matches];
        }

        IndexWatch[] WatchesBefore(int count)
        {
            var matches = new List<IndexWatch>();
            foreach (var watch in _indexes.Values)
            {
                if ((uint)watch.Index < (uint)count)
                    matches.Add(watch);
            }

            return [.. matches];
        }

        Presence[] SnapshotPresences()
        {
            var extra = _nullPresence == null ? 0 : 1;
            var matches = new Presence[_presences.Count + extra];
            _presences.Values.CopyTo(matches, 0);
            if (extra == 1)
                matches[matches.Length - 1] = _nullPresence;
            return matches;
        }

        IndexWatch GetOrCreateIndex(int index)
        {
            if (!_indexes.TryGetValue(index, out var watch))
            {
                watch = new IndexWatch(this, index);
                _indexes.Add(index, watch);
            }

            return watch;
        }

        Presence GetOrCreatePresence(T item)
        {
            if (IsNull(item))
            {
                if (_nullPresence == null)
                    _nullPresence = new Presence(this, item);
                return _nullPresence;
            }

            if (!_presences.TryGetValue(item, out var presence))
            {
                presence = new Presence(this, item);
                _presences.Add(item, presence);
            }

            return presence;
        }

        void RemoveIndexLocked(IndexWatch watch)
        {
            if (_indexes.TryGetValue(watch.Index, out var current) && ReferenceEquals(current, watch))
                _indexes.Remove(watch.Index);
        }

        void RemovePresenceLocked(Presence presence)
        {
            if (IsNull(presence.Item))
            {
                if (ReferenceEquals(_nullPresence, presence))
                    _nullPresence = null;
                return;
            }

            if (_presences.TryGetValue(presence.Item, out var current) && ReferenceEquals(current, presence))
                _presences.Remove(presence.Item);
        }

        sealed class IndexWatch(ReactiveList<T> owner, int index) : Register
        {
            int _listeners;

            public int Index { get; } = index;

            protected override object SyncRoot => owner;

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
                        owner.RemoveIndexLocked(this);
                    return true;
                }
            }
        }

        sealed class Presence(ReactiveList<T> owner, T item) : Register
        {
            int _listeners;

            public T Item { get; } = item;

            protected override object SyncRoot => owner;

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

        sealed class ObjectEquals : IEqualityComparer<T>
        {
            public static readonly ObjectEquals Instance = new ObjectEquals();

            public bool Equals(T x, T y)
            {
                return object.Equals(x, y);
            }

            public int GetHashCode(T obj)
            {
                if (ReferenceEquals(obj, null))
                    return 0;
                return obj.GetHashCode();
            }
        }

        /// <summary>
        /// An immutable picture of the list, as returned by <see cref="Value"/>. Keep it across reaction runs and pass
        /// it to <see cref="Diff"/> later to learn which indexes changed in between.
        /// </summary>
        /// <remarks>
        /// A picture never changes, and reads on it record nothing. Enumeration is in index order. A picture keeps no
        /// older picture alive. See semantics-cs.md 12.30 and 12.31.
        /// </remarks>
        public sealed class Version : IEnumerable<T>
        {
            readonly IndexTree<T>.Node _root;

            Version(IndexTree<T>.Node root, int count)
            {
                _root = root;
                Count = count;
            }

            internal static Version CreateEmpty()
            {
                return new Version(null, 0);
            }

            internal static Version FromItems(T[] items)
            {
                return new Version(IndexTree<T>.FromItems(items), items.Length);
            }

            /// <summary>The number of elements in this picture. Records nothing.</summary>
            public int Count { get; }

            /// <summary>The value at <paramref name="index"/> in this picture. Records nothing.</summary>
            /// <param name="index">The position.</param>
            /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the picture.</exception>
            public T this[int index]
            {
                get
                {
                    if ((uint)index >= (uint)Count)
                        throw new ArgumentOutOfRangeException(nameof(index));
                    return IndexTree<T>.Get(_root, index);
                }
            }

            /// <summary>Tells whether <paramref name="item"/> occurs in this picture, by <see cref="object.Equals(object, object)"/>. Records nothing.</summary>
            /// <param name="item">The value to look for.</param>
            /// <returns>True when the value occurs at least once.</returns>
            public bool Contains(T item)
            {
                return IndexOf(item) >= 0;
            }

            /// <summary>Returns the first position in this picture whose value <see cref="object.Equals(object, object)"/> accepts. Records nothing.</summary>
            /// <param name="item">The value to look for.</param>
            /// <returns>The first matching index, or -1.</returns>
            public int IndexOf(T item)
            {
                for (var i = 0; i < Count; i++)
                {
                    if (Equals(this[i], item))
                        return i;
                }

                return -1;
            }

            /// <summary>
            /// Returns the changes from <paramref name="previous"/> to this picture, index by index.
            /// </summary>
            /// <remarks>
            /// <para>A change is <see cref="ChangeKind.Updated"/> where both pictures have the index and the values differ,
            /// <see cref="ChangeKind.Added"/> for an index past the older length, and <see cref="ChangeKind.Removed"/> for an
            /// index past the newer length. Changes come in index order. An insert in the middle therefore shows as <c>Updated</c> at the shifted indexes and <c>Added</c> at the new tail.</para>
            /// <para>Diff changes neither picture and does not mark either as seen. Blocks both pictures still share are
            /// skipped. See semantics-cs.md 12.30 and 12.33.</para>
            /// </remarks>
            /// <param name="previous">An earlier picture of this list. Null counts as empty.</param>
            /// <returns>The changes, or an empty array when the pictures hold the same values.</returns>
            /// <example>
            /// <code>
            /// ReactiveList&lt;string&gt;.Version seen = null;
            /// reactor.Add(() =&gt;
            /// {
            ///     var current = items.Value;
            ///     foreach (var change in current.Diff(seen))
            ///         Console.WriteLine($"{change.Kind} [{change.Index}] = {change.Value}");
            ///     seen = current;
            /// });
            /// </code>
            /// </example>
            public Change[] Diff(Version previous)
            {
                var older = previous == null ? null : previous._root;
                var olderCount = previous == null ? 0 : previous.Count;
                if (ReferenceEquals(_root, older))
                    return [];
                var changes = new List<Change>();
                var limit = olderCount < Count ? olderCount : Count;
                var index = 0;
                while (index < limit)
                {
                    var shared = IndexTree<T>.LargestShared(older, _root, index);
                    if (shared > 0)
                    {
                        index += shared;
                        continue;
                    }

                    var before = IndexTree<T>.Get(older, index);
                    var after = IndexTree<T>.Get(_root, index);
                    if (!Equals(before, after))
                        changes.Add(new Change(ChangeKind.Updated, index, after, before));
                    index++;
                }

                for (var added = limit; added < Count; added++)
                    changes.Add(new Change(ChangeKind.Added, added, IndexTree<T>.Get(_root, added), default(T)));
                for (var removed = limit; removed < olderCount; removed++)
                    changes.Add(new Change(ChangeKind.Removed, removed, IndexTree<T>.Get(older, removed), default(T)));
                return changes.Count == 0 ? [] : [.. changes];
            }

            /// <summary>Enumerates this picture in index order. Records nothing.</summary>
            /// <returns>An enumerator over the elements.</returns>
            public IEnumerator<T> GetEnumerator() => new IndexTree<T>.Enumerator(_root);
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

            internal int NodeCount => IndexTree<T>.CountNodes(_root);

            internal static int Shared(Version left, Version right)
            {
                var older = left == null ? null : left._root;
                var newer = right == null ? null : right._root;
                return IndexTree<T>.CountShared(older, newer);
            }

            internal void CheckTree()
            {
                IndexTree<T>.Check(_root);
                if (_root == null)
                {
                    if (Count != 0)
                        throw new InvalidOperationException("An empty picture reported a count.");
                    return;
                }

                if (_root.Count != Count)
                    throw new InvalidOperationException("Picture count does not match its blocks.");
            }

            internal Version Inserted(int index, T item)
            {
                return new Version(IndexTree<T>.Insert(_root, index, item), Count + 1);
            }

            internal Version RemovedAt(int index)
            {
                return new Version(IndexTree<T>.RemoveAt(_root, index), Count - 1);
            }

            internal Version Set(int index, T value, out T previous, out bool changed)
            {
                var root = IndexTree<T>.Set(_root, index, value, out previous, out changed);
                if (!changed)
                    return this;
                return new Version(root, Count);
            }
        }

        /// <summary>The kind of one entry in the result of <see cref="Version.Diff"/>.</summary>
        /// <remarks>See semantics-cs.md 12.30.</remarks>
        public enum ChangeKind
        {
            /// <summary>The index is past the older length: a value appeared there.</summary>
            Added,
            /// <summary>The index is past the newer length: its value left.</summary>
            Removed,
            /// <summary>Both pictures have the index, with different values.</summary>
            Updated
        }

        /// <summary>One change at one index between two pictures of the list, as returned by <see cref="Version.Diff"/>.</summary>
        public readonly struct Change
        {
            /// <summary>Creates a change.</summary>
            /// <param name="kind">What happened at the index.</param>
            /// <param name="index">The index.</param>
            /// <param name="value">The new value, or for <see cref="ChangeKind.Removed"/> the value that left.</param>
            /// <param name="previous">The replaced value, for <see cref="ChangeKind.Updated"/>.</param>
            public Change(ChangeKind kind, int index, T value, T previous)
            {
                Kind = kind;
                Index = index;
                Value = value;
                Previous = previous;
            }

            /// <summary>What happened at the index: added, removed or updated.</summary>
            public ChangeKind Kind { get; }
            /// <summary>The index that changed.</summary>
            public int Index { get; }
            /// <summary>The new value, or for <see cref="ChangeKind.Removed"/> the value that left.</summary>
            public T Value { get; }
            /// <summary>The replaced value for <see cref="ChangeKind.Updated"/>; <c>default(T)</c> otherwise.</summary>
            public T Previous { get; }
        }
    }
}
