using System;
using System.Collections;
using System.Collections.Generic;

namespace Fluorine
{
    /// <summary>
    /// A reactive fixed-length sequence of slots. Reactions can depend on one slot through the indexer, or on the
    /// whole array through <see cref="Value"/>; every change publishes an immutable picture.
    /// </summary>
    /// <remarks>
    /// <para>The length is fixed by the constructor. An index is a slot: writing one index does not move another.
    /// The indexer getter records a read on the value at that index, so changing that slot triggers the reaction
    /// and another slot does not. <see cref="Value"/>, <see cref="Count"/>, <see cref="Length"/> and enumeration
    /// record a read on the whole array. Element values are compared as register values, with
    /// <see cref="object.Equals(object, object)"/>: an equal write stores nothing, publishes nothing and triggers
    /// nothing.</para>
    /// <para>Reading and writing can be done from any thread, and creating an array needs no scheduler. A picture
    /// shares unchanged blocks with the picture it was built from and keeps no older picture alive.
    /// See semantics-cs.md 12.28–12.30.</para>
    /// </remarks>
    /// <typeparam name="T">The element type.</typeparam>
    /// <example>
    /// <code>
    /// var cells = new ReactiveArray&lt;double&gt;(9);
    /// reactor.Add(() =&gt; centre.Text = cells[4].ToString());   // depends on slot 4 only
    /// cells[4] = 1.5;    // the reaction runs again
    /// cells[0] = 2.0;    // it does not
    /// </code>
    /// </example>
    public sealed class ReactiveArray<T> : Register, IEnumerable<T>
    {
        readonly int _length;
        readonly Dictionary<int, IndexWatch> _indexes = new Dictionary<int, IndexWatch>();
        readonly Version _empty;
        Version _version;

        /// <summary>
        /// Creates an array of <paramref name="length"/> slots, each holding <c>default(T)</c>. Construction triggers nothing.
        /// </summary>
        /// <param name="length">The number of slots.</param>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="length"/> is negative.</exception>
        public ReactiveArray(int length)
        {
            if (length < 0)
                throw new ArgumentOutOfRangeException(nameof(length));
            _length = length;
            _empty = Version.CreateEmpty();
            _version = length == 0 ? _empty : Version.FromItems(new T[length]);
        }

        /// <summary>
        /// Creates an array that holds <paramref name="items"/> in order and takes its length from them.
        /// Construction triggers nothing.
        /// </summary>
        /// <param name="items">The initial contents.</param>
        /// <exception cref="ArgumentNullException"><paramref name="items"/> is null.</exception>
        public ReactiveArray(IEnumerable<T> items)
        {
            if (items == null)
                throw new ArgumentNullException(nameof(items));
            List<T> buffer = [.. items];
            _length = buffer.Count;
            _empty = Version.CreateEmpty();
            _version = _length == 0 ? _empty : Version.FromItems([.. buffer]);
        }

        /// <summary>The number of slots, fixed at construction. The same number as <see cref="Count"/>.</summary>
        /// <remarks>Records a read on the whole array. See semantics-cs.md 12.28 and 12.30.</remarks>
        public int Length => Count;

        /// <summary>
        /// The current picture of the array. Read it to enumerate the elements, or keep it to <c>Diff</c> against later.
        /// </summary>
        /// <remarks>Records a read on the whole array: every write that changes the picture triggers the reaction.
        /// See semantics-cs.md 12.28 and 12.30.</remarks>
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
        /// <remarks>Records a read on the whole array. See semantics-cs.md 12.30.</remarks>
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
        /// Gets or replaces the value in slot <paramref name="index"/>. Reading it inside a reaction subscribes to that
        /// one slot.
        /// </summary>
        /// <remarks>
        /// The getter records a read on the value at that index; changing that slot triggers the reaction, another
        /// slot does not. The setter writes like <see cref="SetValue(int, T)"/>. See semantics-cs.md 12.29.
        /// </remarks>
        /// <param name="index">The slot, from 0 to <see cref="Length"/> - 1.</param>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the array. Nothing is recorded or written.</exception>
        public T this[int index]
        {
            get
            {
                if ((uint)index >= (uint)_length)
                    throw new ArgumentOutOfRangeException(nameof(index));
                if (!Reaction.IsRecording)
                {
                    lock (this)
                        return _version[index];
                }

                // Subscribe before reading, and keep that pair atomic with publication.
                lock (this)
                {
                    GetOrCreate(index).RecordRead();
                    return _version[index];
                }
            }
            set => SetValue(index, value);
        }

        /// <summary>
        /// Replaces the value at <paramref name="index"/>, and tells whether the picture changed.
        /// </summary>
        /// <remarks>
        /// An equal value stores nothing, publishes nothing and triggers nothing, and the stored instance stays.
        /// An out-of-range write throws and publishes nothing. Records no read. See semantics-cs.md 12.29.
        /// </remarks>
        /// <param name="index">The position to write.</param>
        /// <param name="value">The value to store.</param>
        /// <returns>True when the picture changed.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the array.</exception>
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
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the array.</exception>
        public bool SetValue(int index, T value, out T oldValue)
        {
            if ((uint)index >= (uint)_length)
                throw new ArgumentOutOfRangeException(nameof(index));
            while (true)
            {
                Version current;
                lock (this)
                    current = _version;
                var next = current.Set(index, value, out oldValue, out var changed);
                if (!changed)
                {
                    if (Still(current))
                        return false;
                    continue;
                }

                if (Publish(current, next, index))
                    return true;
            }
        }

        /// <summary>Enumerates the current picture, <see cref="Value"/>, in index order.</summary>
        /// <remarks>Records a read on the whole array. See semantics-cs.md 12.30.</remarks>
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

        internal void CheckInvariants()
        {
            lock (this)
            {
                if (_version.Count != _length)
                    throw new InvalidOperationException("The picture length left the array length.");
                _version.CheckTree();
            }
        }

        bool Still(Version current)
        {
            lock (this)
                return ReferenceEquals(_version, current);
        }

        bool Publish(Version current, Version next, int index)
        {
            IndexWatch watch;
            lock (this)
            {
                if (!ReferenceEquals(_version, current))
                    return false;
                _version = next;
                _indexes.TryGetValue(index, out watch);
            }

            TriggerReactions();
            if (watch != null)
                watch.TriggerReactions();
            return true;
        }

        IndexWatch GetOrCreate(int index)
        {
            if (!_indexes.TryGetValue(index, out var watch))
            {
                watch = new IndexWatch(this, index);
                _indexes.Add(index, watch);
            }

            return watch;
        }

        void RemoveIndexLocked(IndexWatch watch)
        {
            if (_indexes.TryGetValue(watch.Index, out var current) && ReferenceEquals(current, watch))
                _indexes.Remove(watch.Index);
        }

        sealed class IndexWatch(ReactiveArray<T> owner, int index) : Register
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

        /// <summary>
        /// An immutable picture of the array, as returned by <see cref="Value"/>. Keep it across reaction runs and pass
        /// it to <see cref="Diff"/> later to learn which indexes changed in between.
        /// </summary>
        /// <remarks>
        /// A picture never changes, and reads on it record nothing. Enumeration is in index order. A picture keeps no
        /// older picture alive. See semantics-cs.md 12.30.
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

            /// <summary>
            /// Returns the changes from <paramref name="previous"/> to this picture, index by index.
            /// </summary>
            /// <remarks>
            /// <para>A change is <see cref="ChangeKind.Updated"/> where both pictures have the index and the values differ,
            /// <see cref="ChangeKind.Added"/> for an index past the older length, and <see cref="ChangeKind.Removed"/> for an
            /// index past the newer length. Changes come in index order.</para>
            /// <para>Diff changes neither picture and does not mark either as seen. Blocks both pictures still share are
            /// skipped. See semantics-cs.md 12.30.</para>
            /// </remarks>
            /// <param name="previous">An earlier picture of this array. Null counts as empty.</param>
            /// <returns>The changes, or an empty array when the pictures hold the same values.</returns>
            /// <example>
            /// <code>
            /// ReactiveArray&lt;string&gt;.Version seen = null;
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

        /// <summary>One change at one index between two pictures of the array, as returned by <see cref="Version.Diff"/>.</summary>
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
