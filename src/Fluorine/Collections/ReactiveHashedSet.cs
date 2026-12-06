using System;
using System.Collections;
using System.Collections.Generic;

namespace Fluorine
{
    /// <summary>
    /// The unordered <see cref="ReactiveSet{T}"/>: elements are matched with an equality comparer, using its
    /// <c>Equals</c> and <c>GetHashCode</c>. Create one with <see cref="ReactiveSet{T}.Create(IEqualityComparer{T})"/>
    /// or <see cref="ReactiveSet{T}.Create(bool)"/>.
    /// </summary>
    /// <remarks>
    /// <para>Enumeration order is not specified. A hash code must stay stable while its element is present.
    /// <see cref="Add"/> leaves a stored element in place, and <see cref="Version.Diff(Version)"/> reports
    /// <see cref="ChangeKind.Updated"/> when two pictures hold different instances of a reference type for the
    /// same element.</para>
    /// <para>All reading, writing and triggering rules are those of <see cref="ReactiveSet{T}"/>. A picture shares
    /// unchanged structure with the picture it was built from and does not point back at it, so a picture
    /// nobody holds can be collected. See semantics-cs.md 12.1–12.16.</para>
    /// </remarks>
    /// <typeparam name="T">The element type.</typeparam>
    public sealed class ReactiveHashedSet<T> : ReactiveSet<T>
    {
        readonly IEqualityComparer<T> _comparer;
        readonly Dictionary<T, Membership> _memberships;
        readonly Version _empty;
        readonly bool _allowsNull;
        Version _version;
        Membership _nullMembership;

        /// <summary>
        /// Creates an empty set with <see cref="EqualityComparer{T}.Default"/>. <see cref="ReactiveSet{T}.Create(bool)"/> is the usual way to make a set.
        /// </summary>
        public ReactiveHashedSet(): this(null)
        {
        }

        /// <summary>
        /// Creates an empty set that matches elements with <paramref name="comparer"/>.
        /// </summary>
        /// <param name="comparer">The comparer for the elements. Null means <see cref="EqualityComparer{T}.Default"/>.</param>
        public ReactiveHashedSet(IEqualityComparer<T> comparer)
        {
            _comparer = comparer ?? EqualityComparer<T>.Default;
            _empty = Version.CreateEmpty(_comparer, this);
            _version = _empty;
            _allowsNull = default(T) == null;
            _memberships = new Dictionary<T, Membership>(_comparer);
        }

        /// <summary>
        /// Creates a set that starts with the elements of <paramref name="items"/>. Construction triggers nothing.
        /// </summary>
        /// <param name="items">The initial elements.</param>
        /// <param name="comparer">The comparer for the elements. Null means <see cref="EqualityComparer{T}.Default"/>.</param>
        /// <exception cref="ArgumentNullException"><paramref name="items"/> is null.</exception>
        public ReactiveHashedSet(IEnumerable<T> items, IEqualityComparer<T> comparer = null): this(comparer)
        {
            if (items == null)
                throw new ArgumentNullException(nameof(items));
            var version = _empty;
            foreach (var item in items)
                version = version.Added(item);
            _version = version.Count == 0 ? _empty : version;
        }

        /// <summary>The comparer that matches the elements of this set.</summary>
        /// <remarks>See semantics-cs.md 12.2.</remarks>
        public IEqualityComparer<T> Comparer => _comparer;

        /// <inheritdoc/>
        public override SetVersion<T> Values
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
        public override bool Contains(T item)
        {
            Version version;
            if (!Reaction.IsRecording)
            {
                lock (SyncRoot)
                    version = _version;
                return version.Contains(item);
            }

            // Subscribe before reading, and keep that pair atomic with publication.
            lock (SyncRoot)
            {
                if (!TryGetMembership(item, out var membership))
                {
                    membership = new Membership(this, item);
                    SetMembership(item, membership);
                }

                membership.RecordRead();
                version = _version;
            }

            return version.Contains(item);
        }

        /// <inheritdoc/>
        public override bool Add(T item)
        {
            while (true)
            {
                Version current;
                lock (SyncRoot)
                    current = _version;
                var next = current.Added(item);
                if (ReferenceEquals(next, current))
                    return false;

                Membership membership;
                lock (SyncRoot)
                {
                    if (!ReferenceEquals(_version, current))
                        continue;
                    TryGetMembership(item, out membership);
                    _version = next;
                }

                TriggerReactions();
                if (membership != null)
                    membership.TriggerReactions();
                return true;
            }
        }

        /// <inheritdoc/>
        public override bool Remove(T item)
        {
            while (true)
            {
                Version current;
                lock (SyncRoot)
                    current = _version;
                var next = current.Removed(item);
                if (ReferenceEquals(next, current))
                    return false;
                if (next.Count == 0)
                    next = _empty;

                Membership membership;
                lock (SyncRoot)
                {
                    if (!ReferenceEquals(_version, current))
                        continue;
                    TryGetMembership(item, out membership);
                    _version = next;
                }

                TriggerReactions();
                if (membership != null)
                    membership.TriggerReactions();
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
                Membership membership;
                lock (SyncRoot)
                    TryGetMembership(item, out membership);

                if (membership != null)
                    membership.TriggerReactions();
            }
        }

        /// <inheritdoc/>
        public override bool Set(IEnumerable<T> items)
        {
            if (items == null)
                throw new ArgumentNullException(nameof(items));

            var incoming = new HashSet<T>(items, _comparer);
            while (true)
            {
                Version current;
                lock (SyncRoot)
                    current = _version;

                var next = current;
                var added = new List<T>();
                var removed = new List<T>();
                foreach (var item in incoming)
                {
                    if (!current.Contains(item))
                    {
                        next = next.Added(item);
                        added.Add(item);
                    }
                }

                foreach (var item in current)
                {
                    if (!incoming.Contains(item))
                    {
                        next = next.Removed(item);
                        removed.Add(item);
                    }
                }

                if (added.Count == 0 && removed.Count == 0)
                {
                    lock (SyncRoot)
                    {
                        if (ReferenceEquals(_version, current))
                            return false;
                    }
                    continue;
                }

                if (next.Count == 0)
                    next = _empty;

                List<Membership> memberships;
                lock (SyncRoot)
                {
                    if (!ReferenceEquals(_version, current))
                        continue;
                    memberships = new List<Membership>();
                    foreach (var item in added)
                    {
                        TryGetMembership(item, out var membership);
                        if (membership != null)
                            memberships.Add(membership);
                    }

                    foreach (var item in removed)
                    {
                        TryGetMembership(item, out var membership);
                        if (membership != null)
                            memberships.Add(membership);
                    }

                    _version = next;
                }

                TriggerReactions();
                foreach (var membership in memberships)
                    membership.TriggerReactions();
                return true;
            }
        }
        
        /// <inheritdoc/>
        public override bool Apply(IEnumerable<SetChange<T>> changes)
        {
            if (changes == null)
                throw new ArgumentNullException(nameof(changes));

            var recipe = new List<SetChange<T>>(changes);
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
                        if (!next.Contains(change.Item))
                            throw new ReactiveException("Apply cannot remove an element that is not in the set.");
                        next = next.Removed(change.Item);
                    }
                }

                foreach (var change in recipe)
                {
                    if (change.Kind == ChangeKind.Added)
                    {
                        if (next.Contains(change.Item))
                            throw new ReactiveException("Apply cannot add an element that is already in the set.");
                        next = next.Added(change.Item);
                    }
                }

                foreach (var change in recipe)
                {
                    if (change.Kind == ChangeKind.Updated)
                    {
                        if (!next.Contains(change.Item))
                            throw new ReactiveException("Apply cannot update an element that is not in the set.");
                        next = next.Replaced(change.Item);
                    }
                }


                var net = next.Diff(current);
                if (net.Length == 0)
                {
                    lock (SyncRoot)
                    {
                        if (ReferenceEquals(_version, current))
                            return false;
                    }
                    continue;
                }

                if (next.Count == 0)
                    next = _empty;

                List<Membership> memberships;
                lock (SyncRoot)
                {
                    if (!ReferenceEquals(_version, current))
                        continue;
                    memberships = new List<Membership>();
                    foreach (var change in net)
                    {
                        if (change.Kind == ChangeKind.Updated)
                            continue;
                        TryGetMembership(change.Item, out var membership);
                        if (membership != null)
                            memberships.Add(membership);
                    }

                    _version = next;
                }

                TriggerReactions();
                foreach (var membership in memberships)
                    membership.TriggerReactions();
                return true;
            }
        }

        /// <inheritdoc/>
        public override IEnumerator<T> GetEnumerator() => Values.GetEnumerator();

        internal int WatchedMemberships
        {
            get
            {
                lock (SyncRoot)
                    return _memberships.Count + (_nullMembership == null ? 0 : 1);
            }
        }

        bool IsNullItem(T item) => _allowsNull && item == null;

        bool TryGetMembership(T item, out Membership membership)
        {
            if (IsNullItem(item))
            {
                membership = _nullMembership;
                return membership != null;
            }

            return _memberships.TryGetValue(item, out membership);
        }

        void SetMembership(T item, Membership membership)
        {
            if (IsNullItem(item))
                _nullMembership = membership;
            else
                _memberships.Add(item, membership);
        }

        void RemoveMembershipLocked(Membership membership)
        {
            if (IsNullItem(membership.Item))
            {
                if (ReferenceEquals(_nullMembership, membership))
                    _nullMembership = null;
                return;
            }

            if (_memberships.TryGetValue(membership.Item, out var current) &&
                ReferenceEquals(current, membership))
                _memberships.Remove(membership.Item);
        }

        sealed class Membership(ReactiveHashedSet<T> owner, T item) : Register
        {
            int _listeners;

            public T Item { get; } = item;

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
                        owner.RemoveMembershipLocked(this);
                    return true;
                }
            }
        }

        /// <summary>
        /// The picture type of <see cref="ReactiveHashedSet{T}"/>, returned by <see cref="Values"/> as a <see cref="SetVersion{T}"/>.
        /// </summary>
        /// <remarks>
        /// It never changes and reads on it record nothing. Enumeration order is not specified.
        /// See semantics-cs.md 12.11–12.15.
        /// </remarks>
        public sealed class Version : SetVersion<T>
        {
            readonly IEqualityComparer<T> _comparer;
            readonly Node _root;
            readonly object _owner;

            Version(Node root, int count, IEqualityComparer<T> comparer, object owner)
            {
                _root = root;
                Count = count;
                _comparer = comparer ?? EqualityComparer<T>.Default;
                _owner = owner;
            }

            internal static Version CreateEmpty(IEqualityComparer<T> comparer, object owner)
                => new(null, 0, comparer, owner);

            /// <inheritdoc/>
            public override int Count { get; }
            
            /// <inheritdoc/>
            public override bool Contains(T item) 
                => _root != null && _root.Contains(_comparer.GetHashCode(item), item, 0, _comparer);

            /// <inheritdoc/>
            public override SetChange<T>[] Diff(SetVersion<T> previous)
            {
                var older = previous as Version;
                if (previous != null && older == null)
                    throw new ReactiveException("Versions can only be compared if they come from the same set.");
                return Diff(older);
            }

            /// <summary>
            /// Returns the net changes from <paramref name="previous"/> to this picture, as
            /// <see cref="Diff(SetVersion{T})"/> does, for a caller that holds the concrete picture type.
            /// </summary>
            /// <param name="previous">An earlier picture of the same set. Null counts as empty.</param>
            /// <returns>The changes, or an empty array when the pictures hold the same members.</returns>
            /// <exception cref="ReactiveException"><paramref name="previous"/> is a picture of another set.</exception>
            public SetChange<T>[] Diff(Version previous)
            {
                if (previous != null && !ReferenceEquals(previous._owner, _owner))
                    throw new ReactiveException("Versions can only be compared if they come from the same set.");
                var older = previous?._root;
                if (ReferenceEquals(_root, older))
                    return [];
                var changes = new List<SetChange<T>>();
                DiffNodes(older, _root, _comparer, changes);
                return changes.Count == 0 ? [] : [.. changes];
            }

  
            /// <inheritdoc/>
            public override IEnumerator<T> GetEnumerator() => _root == null ? Empty() : _root.GetEnumerator();

            private IEnumerator<T> Empty()
            {
                yield break;
            }
            
            internal Version Added(T item)
            {
                var hash = _comparer.GetHashCode(item);
                if (_root == null)
                    return new Version(new Leaf(hash, item), 1, _comparer, _owner);
                var root = _root.Add(hash, item, 0, _comparer, out var added);
                if (!added)
                    return this;
                return new Version(root, Count + 1, _comparer, _owner);
            }

            internal Version Replaced(T item)
            {
                if (_root == null)
                    return Added(item);
                var hash = _comparer.GetHashCode(item);
                if (!_root.TryGet(hash, item, 0, _comparer, out var stored))
                    return Added(item);
                if (SameInstance(stored, item))
                    return this;
                return Removed(item).Added(item);
            }

            internal Version Removed(T item)
            {
                if (_root == null)
                    return this;
                var hash = _comparer.GetHashCode(item);
                var root = _root.Remove(hash, item, 0, _comparer, out var removed);
                if (!removed)
                    return this;
                if (root == null)
                    return new Version(null, 0, _comparer, _owner);
                return new Version(root, Count - 1, _comparer, _owner);
            }

            static void DiffNodes(Node older, Node newer, IEqualityComparer<T> comparer, List<SetChange<T>> changes)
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

                var oldItems = new List<T>();
                if (older!=null) oldItems.AddRange(older);
                var newItems = new List<T>();
                if (newer!=null) newItems.AddRange(newer);
                
                var newIndex = new Dictionary<T, int>(newItems.Count, comparer);
                var nullIndex = -1;
                for (var j = 0; j < newItems.Count; j++)
                {
                    if (newItems[j] == null) nullIndex = j;
                    else newIndex[newItems[j]] = j;
                }
                var matched = new bool[newItems.Count];
                foreach (var old in oldItems)
                {
                    int j;
                    var found = old == null ? (j = nullIndex) >= 0 : newIndex.TryGetValue(old, out j);
                    if (!found)
                    {
                        changes.Add(new SetChange<T>(ChangeKind.Removed, old));
                        continue;
                    }
                    matched[j] = true;
                    if (!SameInstance(old, newItems[j]))
                        changes.Add(new SetChange<T>(ChangeKind.Updated, newItems[j], old));
                }
                for (var j = 0; j < newItems.Count; j++)
                    if (!matched[j])
                        changes.Add(new SetChange<T>(ChangeKind.Added, newItems[j]));
            }
        }
        

        // Equals already matched. Value types have no instance to tell apart.
        static bool SameInstance(T stored, T incoming)
        {
            if (typeof(T).IsValueType)
                return true;
            return ReferenceEquals(stored, incoming);
        }

        abstract class Node: IEnumerable<T>
        {
            public abstract bool Contains(int hash, T item, int shift, IEqualityComparer<T> comparer);
            public abstract bool TryGet(int hash, T item, int shift, IEqualityComparer<T> comparer, out T stored);
            public abstract Node Add(int hash, T item, int shift, IEqualityComparer<T> comparer, out bool added);
            public abstract Node Remove(int hash, T item, int shift, IEqualityComparer<T> comparer, out bool removed);

            private static int Index(int hash, int shift) => (int)(((uint)hash >> shift) & 31);
            protected static uint Bit(int hash, int shift) => 1u << Index(hash, shift);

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

            protected static Node Join(int hashA, Node a, int hashB, Node b, int shift)
            {
                if (hashA == hashB)
                    throw new InvalidOperationException("Cannot join the same hashes");
                if (shift > 30)
                    throw new ReactiveException("Hash trie could not place two different hashes.");
                var ia = Index(hashA, shift);
                var ib = Index(hashB, shift);
                if (ia != ib)
                {
                    var bitmap = (1u << ia) | (1u << ib);
                    var children = ia < ib ? new[] { a, b } : new[] { b, a };
                    return new Branch(bitmap, children);
                }

                var child = Join(hashA, a, hashB, b, shift + 5);
                return new Branch(1u << ia, [child]);
            }
            
            sealed class Enumerator : IEnumerator<T>
            {
                // 32-bit hash, 5 bits per level: at most 7 branch levels, plus the root slot.
                const int MaxDepth = 8;
                readonly Node[][] _nodes = new Node[MaxDepth][];
                readonly int[] _next = new int[MaxDepth];
                int _depth;
                T[] _collision;
                int _collisionNext;
                public Enumerator(Node root)
                {
                    _nodes[0] = [root];
                }
                public T Current { get; private set; }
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
                                Current = leaf.Item;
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

            public IEnumerator<T> GetEnumerator() => new Enumerator(this);
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        private sealed class Leaf(int hash, T item) : Node
        {
            private int Hash { get; } = hash;
            public T Item { get; } = item;

            public override bool Contains(int hash, T item, int shift, IEqualityComparer<T> comparer) 
                => Hash == hash && comparer.Equals(Item, item);

            public override bool TryGet(int hash, T item, int shift, IEqualityComparer<T> comparer, out T stored)
            {
                if (Hash == hash && comparer.Equals(Item, item))
                {
                    stored = Item;
                    return true;
                }

                stored = default;
                return false;
            }

            public override Node Add(int hash, T item, int shift, IEqualityComparer<T> comparer, out bool added)
            {
                if (Hash == hash && comparer.Equals(Item, item))
                {
                    added = false;
                    return this;
                }

                added = true;
                if (Hash == hash)
                    return new Collision(hash, [Item, item]);
                return Join(Hash, this, hash, new Leaf(hash, item), shift);
            }

            public override Node Remove(int hash, T item, int shift, IEqualityComparer<T> comparer, out bool removed)
            {
                if (Hash == hash && comparer.Equals(Item, item))
                {
                    removed = true;
                    return null;
                }

                removed = false;
                return this;
            }
        }

        private sealed class Collision(int hash, T[] items) : Node
        {
            private int Hash { get; } = hash;
            public T[] Items { get; } = items;

            public override bool Contains(int hash, T item, int shift, IEqualityComparer<T> comparer)
            {
                if (Hash != hash)
                    return false;
                for (var i = 0; i < Items.Length; i++)
                {
                    if (comparer.Equals(Items[i], item))
                        return true;
                }

                return false;
            }

            public override bool TryGet(int hash, T item, int shift, IEqualityComparer<T> comparer, out T stored)
            {
                if (Hash == hash)
                {
                    for (var i = 0; i < Items.Length; i++)
                    {
                        if (comparer.Equals(Items[i], item))
                        {
                            stored = Items[i];
                            return true;
                        }
                    }
                }

                stored = default;
                return false;
            }

            public override Node Add(int hash, T item, int shift, IEqualityComparer<T> comparer, out bool added)
            {
                if (Hash != hash)
                {
                    added = true;
                    return Join(Hash, this, hash, new Leaf(hash, item), shift);
                }

                for (var i = 0; i < Items.Length; i++)
                {
                    if (comparer.Equals(Items[i], item))
                    {
                        added = false;
                        return this;
                    }
                }

                added = true;
                var next = new T[Items.Length + 1];
                Array.Copy(Items, next, Items.Length);
                next[Items.Length] = item;
                return new Collision(Hash, next);
            }

            public override Node Remove(int hash, T item, int shift, IEqualityComparer<T> comparer, out bool removed)
            {
                if (Hash != hash)
                {
                    removed = false;
                    return this;
                }

                var index = -1;
                for (var i = 0; i < Items.Length; i++)
                {
                    if (comparer.Equals(Items[i], item))
                    {
                        index = i;
                        break;
                    }
                }

                if (index < 0)
                {
                    removed = false;
                    return this;
                }

                removed = true;
                if (Items.Length == 1)
                    return null;
                if (Items.Length == 2)
                    return new Leaf(Hash, Items[index == 0 ? 1 : 0]);
                var next = new T[Items.Length - 1];
                Array.Copy(Items, 0, next, 0, index);
                Array.Copy(Items, index + 1, next, index, Items.Length - index - 1);
                return new Collision(Hash, next);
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

            public override bool Contains(int hash, T item, int shift, IEqualityComparer<T> comparer)
            {
                var bit = Bit(hash, shift);
                if ((Bitmap & bit) == 0)
                    return false;
                return Children[Slot(bit)].Contains(hash, item, shift + 5, comparer);
            }

            public override bool TryGet(int hash, T item, int shift, IEqualityComparer<T> comparer, out T stored)
            {
                var bit = Bit(hash, shift);
                if ((Bitmap & bit) == 0)
                {
                    stored = default;
                    return false;
                }

                return Children[Slot(bit)].TryGet(hash, item, shift + 5, comparer, out stored);
            }

            public override Node Add(int hash, T item, int shift, IEqualityComparer<T> comparer, out bool added)
            {
                var bit = Bit(hash, shift);
                if ((Bitmap & bit) == 0)
                {
                    added = true;
                    var index = Slot(bit);
                    var next = new Node[Children.Length + 1];
                    Array.Copy(Children, 0, next, 0, index);
                    next[index] = new Leaf(hash, item);
                    Array.Copy(Children, index, next, index + 1, Children.Length - index);
                    return new Branch(Bitmap | bit, next);
                }

                var slot = Slot(bit);
                var updated = Children[slot].Add(hash, item, shift + 5, comparer, out added);
                if (ReferenceEquals(updated, Children[slot]))
                    return this;
                var copied = (Node[])Children.Clone();
                copied[slot] = updated;
                return new Branch(Bitmap, copied);
            }

            public override Node Remove(int hash, T item, int shift, IEqualityComparer<T> comparer, out bool removed)
            {
                var bit = Bit(hash, shift);
                if ((Bitmap & bit) == 0)
                {
                    removed = false;
                    return this;
                }

                var slot = Slot(bit);
                var updated = Children[slot].Remove(hash, item, shift + 5, comparer, out removed);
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
    }
}
