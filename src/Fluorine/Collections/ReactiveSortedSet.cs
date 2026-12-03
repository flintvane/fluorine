using System;
using System.Collections;
using System.Collections.Generic;

namespace Fluorine
{
    /// <summary>
    /// A sorted set published as immutable versions.
    /// <see cref="Values"/> subscribes to every membership change.
    /// <see cref="Contains"/> subscribes only to that element's presence.
    /// A version shares unchanged blocks with the version it was built from
    /// and does not point back at it, so a version nobody holds can be collected.
    /// Membership uses <see cref="IComparer{T}"/>. Compare returning zero means
    /// the same element. Add leaves an existing member in place. Diff reports
    /// <see cref="ChangeKind.Updated"/> when two pictures hold different instances
    /// of the same member. Enumeration and <see cref="Version.Diff"/> run in
    /// comparer order. Comparison results must stay stable while an element is in the set.
    /// </summary>
    public sealed class ReactiveSortedSet<T> : Register, IReactiveSet<T>
    {
        readonly IComparer<T> _comparer;
        readonly SortedDictionary<T, Membership> _memberships;
        readonly Version _empty;
        readonly bool _allowsNull;
        Version _version;
        Membership _nullMembership;

        public ReactiveSortedSet(): this(null)
        {
        }

        public ReactiveSortedSet(IComparer<T> comparer)
        {
            _comparer = comparer ?? Comparer<T>.Default;
            _empty = Version.CreateEmpty(_comparer, this);
            _version = _empty;
            _allowsNull = default(T) == null;
            _memberships = new SortedDictionary<T, Membership>(_comparer);
        }

        public ReactiveSortedSet(IEnumerable<T> items, IComparer<T> comparer = null)
            : this(comparer)
        {
            if (items == null)
                throw new ArgumentNullException(nameof(items));
            var version = _empty;
            foreach (var item in items)
                version = version.Added(item);
            _version = version.Count == 0 ? _empty : version;
        }

        public IComparer<T> Comparer => _comparer;

        IReactiveSetVersion<T> IReactiveSet<T>.Values => Values;

        public Version Values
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

        public bool Contains(T item)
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

        public bool Add(T item)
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

        public bool Remove(T item)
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
                Membership membership;
                lock (SyncRoot)
                    TryGetMembership(item, out membership);
                if (membership != null)
                    membership.TriggerReactions();
            }
        }

        /// <summary>
        /// Makes the contents equal to <paramref name="items"/>, keeping the
        /// stored instance of an element already present. Publishes one new
        /// <see cref="Version"/> when the contents change, and records no read.
        /// Returns true when the contents changed.
        /// </summary>
        public bool Set(IEnumerable<T> items)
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

        /// <summary>
        /// Executes <paramref name="changes"/> as a recipe on this set: every
        /// <see cref="ChangeKind.Removed"/> first, then every <see cref="ChangeKind.Added"/>,
        /// then every <see cref="ChangeKind.Updated"/>. Publishes one new <see cref="Version"/>
        /// when the contents change, and records no read. Returns true when the contents changed.
        /// A step that does not fit the current contents throws <see cref="ReactiveException"/>
        /// and leaves the set unchanged.
        /// </summary>
        public bool Apply(IEnumerable<SetChange<T>> changes)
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

        public IEnumerator<T> GetEnumerator() => Values.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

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
        /// One published picture of the set. Enumeration and <see cref="Diff"/>
        /// run in comparer order. Diff compares two pictures. It does not mark
        /// either of them as seen.
        /// </summary>
        public sealed class Version : IReactiveSetVersion<T>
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

            public int Count => _root?.Count ?? 0;

            public bool Contains(T item)
            {
                return BlockTree<T>.TryGet(_root, item, _comparer, out _);
            }

            internal int IndexOf(T item) => BlockTree<T>.IndexOf(_root, item, _comparer);
            
            SetChange<T>[] IReactiveSetVersion<T>.Diff(IReactiveSetVersion<T> previous)
            {
                var older = previous as Version;
                if (previous != null && older == null)
                    throw new ReactiveException("Versions can only be compared if they come from the same set.");
                return Diff(older);
            }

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


            public IEnumerator<T> GetEnumerator() => new BlockTree<T>.Enumerator(_root);

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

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
