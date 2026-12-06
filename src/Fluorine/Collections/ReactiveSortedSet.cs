using System;
using System.Collections.Generic;

namespace Fluorine
{
    /// <summary>
    /// The ordered <see cref="ReactiveSet{T}"/>: elements are matched and kept in the order of an
    /// <see cref="IComparer{T}"/>. Create one with <see cref="ReactiveSet{T}.Create(IComparer{T})"/>, or with
    /// <see cref="ReactiveSet{T}.Create(bool)"/> when <typeparamref name="T"/> is comparable.
    /// </summary>
    /// <remarks>
    /// <para>Ordering replaces <c>Equals</c> and <c>GetHashCode</c>: two elements the comparer reports as zero are
    /// the same element. A comparison result must stay stable while the element is present. Enumeration of the
    /// set and of its pictures, and <see cref="Version.Diff(Version)"/>, run in comparer order. <see cref="Add"/>
    /// leaves a stored element in place, and <c>Diff</c> reports <see cref="ChangeKind.Updated"/> when two
    /// pictures hold different instances of a reference type at the same position. A null element is accepted
    /// only when the comparer accepts it.</para>
    /// <para>All reading, writing and triggering rules are those of <see cref="ReactiveSet{T}"/>. A picture shares
    /// unchanged blocks with the picture it was built from and does not point back at it, so a picture nobody
    /// holds can be collected. See semantics-cs.md 12.1–12.16 and 12.24–12.27.</para>
    /// </remarks>
    /// <typeparam name="T">The element type.</typeparam>
    public sealed class ReactiveSortedSet<T> : ReactiveSet<T>
    {
        readonly IComparer<T> _comparer;
        readonly SortedDictionary<T, Membership> _memberships;
        readonly Version _empty;
        readonly bool _allowsNull;
        Version _version;
        Membership _nullMembership;

        /// <summary>
        /// Creates an empty set with <see cref="Comparer{T}.Default"/>. <see cref="ReactiveSet{T}.Create(bool)"/> is the usual way to make a set.
        /// </summary>
        public ReactiveSortedSet() : this(null)
        {
        }

        /// <summary>
        /// Creates an empty set that orders and matches elements with <paramref name="comparer"/>.
        /// </summary>
        /// <param name="comparer">The comparer for the elements. Null means <see cref="Comparer{T}.Default"/>.</param>
        public ReactiveSortedSet(IComparer<T> comparer)
        {
            _comparer = comparer ?? Comparer<T>.Default;
            _empty = Version.CreateEmpty(_comparer, this);
            _version = _empty;
            _allowsNull = default(T) == null;
            _memberships = new SortedDictionary<T, Membership>(_comparer);
        }

        /// <summary>
        /// Creates a set that starts with the elements of <paramref name="items"/>. Construction triggers nothing.
        /// </summary>
        /// <param name="items">The initial elements.</param>
        /// <param name="comparer">The comparer for the elements. Null means <see cref="Comparer{T}.Default"/>.</param>
        /// <exception cref="ArgumentNullException"><paramref name="items"/> is null.</exception>
        public ReactiveSortedSet(IEnumerable<T> items, IComparer<T> comparer = null): this(comparer)
        {
            if (items == null)
                throw new ArgumentNullException(nameof(items));
            var version = _empty;
            foreach (var item in items)
                version = version.Added(item);
            _version = version.Count == 0 ? _empty : version;
        }

        /// <summary>The comparer that orders and matches the elements of this set.</summary>
        /// <remarks>See semantics-cs.md 12.24.</remarks>
        public IComparer<T> Comparer => _comparer;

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
                {
                    if (Still(current))
                        return false;
                    continue;
                }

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
                {
                    if (Still(current))
                        return false;
                    continue;
                }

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

            var incoming = new SortedSet<T>(items, _comparer);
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
                    if (Still(current))
                        return false;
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
                    if (Still(current))
                        return false;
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

        internal void CheckInvariants()
        {
            Version version;
            lock (SyncRoot)
                version = _version;
            version.Check();
        }

        bool Still(Version current)
        {
            lock (SyncRoot)
                return ReferenceEquals(_version, current);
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

        sealed class Membership(ReactiveSortedSet<T> owner, T item) : Register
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
        /// The picture type of <see cref="ReactiveSortedSet{T}"/>, returned by <see cref="Values"/> as a <see cref="SetVersion{T}"/>.
        /// </summary>
        /// <remarks>
        /// It never changes and reads on it record nothing. Enumeration and <c>Diff</c> run in comparer order.
        /// See semantics-cs.md 12.11–12.15 and 12.25.
        /// </remarks>
        public sealed class Version : SetVersion<T>
        {
            readonly IComparer<T> _comparer;
            readonly BlockTree<T>.Node _root;
            readonly object _owner;

            Version(BlockTree<T>.Node root, IComparer<T> comparer, object owner)
            {
                _root = root;
                _comparer = comparer ?? Comparer<T>.Default;
                _owner = owner;
            }

            internal static Version CreateEmpty(IComparer<T> comparer, object owner)
            {
                return new Version(null, comparer, owner);
            }

            /// <inheritdoc/>
            public override int Count => _root?.Count ?? 0;

            /// <inheritdoc/>
            public override bool Contains(T item)
            {
                return BlockTree<T>.TryGet(_root, item, _comparer, out _);
            }

            internal int IndexOf(T item) => BlockTree<T>.IndexOf(_root, item, _comparer);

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
                BlockTree<T>.Diff(older, _root, _comparer, new Sink(changes));
                return changes.Count == 0 ? [] : [.. changes];
            }


            /// <inheritdoc/>
            public override IEnumerator<T> GetEnumerator() => new BlockTree<T>.Enumerator(_root);

            internal int NodeCount => BlockTree<T>.CountNodes(_root);

            internal int SharedWith(Version other)
            {
                return BlockTree<T>.CountShared(_root, other?._root);
            }

            internal void Check()
            {
                BlockTree<T>.Check(_root, _comparer);
            }

            internal Version Added(T item)
            {
                var root = BlockTree<T>.Add(_root, item, _comparer, out var added);
                if (!added)
                    return this;
                return new Version(root, _comparer, _owner);
            }

            internal Version Replaced(T item)
            {
                if (!BlockTree<T>.TryGet(_root, item, _comparer, out var stored))
                    return Added(item);
                if (SameInstance(stored, item))
                    return this;
                return Removed(item).Added(item);
            }

            internal Version Removed(T item)
            {
                var root = BlockTree<T>.Remove(_root, item, _comparer, out var removed);
                if (!removed)
                    return this;
                if (root == null)
                    return new Version(null, _comparer, _owner);
                return new Version(root, _comparer, _owner);
            }

            readonly struct Sink(List<SetChange<T>> changes) : BlockTree<T>.IDiff
            {
                public void Added(T item)
                {
                    changes.Add(new SetChange<T>(ChangeKind.Added, item));
                }

                public void Removed(T item)
                {
                    changes.Add(new SetChange<T>(ChangeKind.Removed, item));
                }

                public void Matched(T older, T newer)
                {
                    if (!SameInstance(older, newer))
                        changes.Add(new SetChange<T>(ChangeKind.Updated, newer, older));
                }
            }
        }

        // Equals already matched. Value types have no instance to tell apart.
        static bool SameInstance(T stored, T incoming)
        {
            if (typeof(T).IsValueType)
                return true;
            return ReferenceEquals(stored, incoming);
        }
    }
}