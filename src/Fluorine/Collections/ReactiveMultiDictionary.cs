using System;
using System.Collections;
using System.Collections.Generic;

namespace Fluorine
{
    /// <summary>
    /// One pair change between two pictures of a multi-dictionary, as returned by
    /// <see cref="MultiDictVersion{TKey,TValue}.Diff"/> and accepted by <see cref="ReactiveMultiDictionary{TKey,TValue}.Apply"/>.
    /// </summary>
    /// <remarks>
    /// <see cref="Kind"/> is <see cref="ChangeKind.Added"/> or <see cref="ChangeKind.Removed"/>.
    /// See semantics-cs.md 12.42 and 12.43.
    /// </remarks>
    /// <typeparam name="TKey">The key type.</typeparam>
    /// <typeparam name="TValue">The value type.</typeparam>
    /// <param name="kind">Whether the pair was added or removed.</param>
    /// <param name="key">The key of the pair.</param>
    /// <param name="value">The value of the pair.</param>
    public readonly struct MultiDictChange<TKey, TValue>(ChangeKind kind, TKey key, TValue value)
    {
        /// <summary>Whether the pair was added or removed.</summary>
        public ChangeKind Kind { get; } = kind;
        /// <summary>The key of the pair.</summary>
        public TKey Key { get; } = key;

        /// <summary>The value of the pair: the added value, or the removed value.</summary>
        public TValue Value { get; } = value;
    }

    /// <summary>
    /// A reactive dictionary that keeps a set of values for each key. Use it for one-to-many relations, such as
    /// tags per document. Create one with <see cref="Create(bool, bool)"/> or one of the comparer overloads.
    /// </summary>
    /// <remarks>
    /// <para>A key with one of its values is a pair; a pair is present or absent. A key is present while at least one
    /// value is stored under it, and leaves with its last value. The keys, and the values, can each be unordered,
    /// matched by an <see cref="IEqualityComparer{T}"/>, or ordered by an <see cref="IComparer{T}"/>. A hash code or a
    /// comparison result must stay stable while that key or value is present.</para>
    /// <para><see cref="Entries"/>, <see cref="Keys"/>, <see cref="Count"/>, <see cref="KeyCount"/> and enumeration
    /// record a read on the whole multi-dictionary. <see cref="ContainsKey"/> records a read on the presence of one
    /// key. <see cref="TryGetValues"/> and <see cref="Contains"/> record a read on the whole group of one key. A write
    /// that changes the contents publishes one picture and returns true; one that changes nothing publishes and
    /// triggers nothing. Writes record no read. A null key throws <see cref="ArgumentNullException"/>. Reading and
    /// writing can be done from any thread, and creating one needs no scheduler. See semantics-cs.md 12.38–12.45.</para>
    /// </remarks>
    /// <typeparam name="TKey">The key type.</typeparam>
    /// <typeparam name="TValue">The value type.</typeparam>
    /// <example>
    /// <code>
    /// var tags = ReactiveMultiDictionary&lt;string, string&gt;.Create(preferSortedValues: true);
    /// reactor.Add(() =&gt;
    /// {
    ///     if (tags.TryGetValues("report.docx", out var values))   // depends on this key's group
    ///         tagLabel.Text = string.Join(", ", values);
    /// });
    /// tags.Add("report.docx", "draft");
    /// tags.Add("report.docx", "finance");
    /// </code>
    /// </example>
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

        /// <summary>
        /// Creates an empty multi-dictionary with unordered keys and unordered values, matched by the given comparers.
        /// </summary>
        /// <remarks>See semantics-cs.md 12.39.</remarks>
        /// <param name="keyComp">The equality comparer for the keys. Null means <see cref="EqualityComparer{T}.Default"/>.</param>
        /// <param name="valComp">The equality comparer for the values. Null means <see cref="EqualityComparer{T}.Default"/>.</param>
        /// <returns>A new, empty multi-dictionary.</returns>
        public static ReactiveMultiDictionary<TKey, TValue> Create(IEqualityComparer<TKey> keyComp, IEqualityComparer<TValue> valComp)
            => new(false, false, keyComp, null, valComp);
        
        /// <summary>
        /// Creates an empty multi-dictionary with unordered keys and ordered values.
        /// </summary>
        /// <remarks>The values of a key enumerate and diff in the order of <paramref name="valComp"/>. See semantics-cs.md 12.39.</remarks>
        /// <param name="keyComp">The equality comparer for the keys. Null means <see cref="EqualityComparer{T}.Default"/>.</param>
        /// <param name="valComp">The comparer for the values. Null means <see cref="Comparer{T}.Default"/>.</param>
        /// <returns>A new, empty multi-dictionary.</returns>
        public static ReactiveMultiDictionary<TKey, TValue> Create(IEqualityComparer<TKey> keyComp, IComparer<TValue> valComp) 
            => new(false, true, keyComp, null, null, valComp);
      
        /// <summary>
        /// Creates an empty multi-dictionary with ordered keys and unordered values.
        /// </summary>
        /// <remarks>The keys enumerate and diff in the order of <paramref name="keyComp"/>. See semantics-cs.md 12.39.</remarks>
        /// <param name="keyComp">The comparer for the keys. Null means <see cref="Comparer{T}.Default"/>.</param>
        /// <param name="valComp">The equality comparer for the values. Null means <see cref="EqualityComparer{T}.Default"/>.</param>
        /// <returns>A new, empty multi-dictionary.</returns>
        public static ReactiveMultiDictionary<TKey, TValue> Create(IComparer<TKey> keyComp, IEqualityComparer<TValue> valComp) 
            => new(true, false, null, keyComp, valComp);
     
        /// <summary>
        /// Creates an empty multi-dictionary with ordered keys and ordered values.
        /// </summary>
        /// <remarks>Pairs enumerate and diff key by key in key order, and the values of a key in value order.
        /// See semantics-cs.md 12.39 and 12.44.</remarks>
        /// <param name="keyComp">The comparer for the keys. Null means <see cref="Comparer{T}.Default"/>.</param>
        /// <param name="valComp">The comparer for the values. Null means <see cref="Comparer{T}.Default"/>.</param>
        /// <returns>A new, empty multi-dictionary.</returns>
        public static ReactiveMultiDictionary<TKey, TValue> Create(IComparer<TKey> keyComp, IComparer<TValue> valComp) 
            => new(true, true, null, keyComp, null, valComp);

        /// <summary>
        /// Creates an empty multi-dictionary with the default comparers. Each side is ordered when its preference is true
        /// and its type is comparable, and unordered otherwise. This is the everyday way to make one.
        /// </summary>
        /// <remarks>
        /// Both flags are preferences: a side whose type is not comparable is quietly unordered.
        /// <see cref="KeysSorted"/> and <see cref="ValuesSorted"/> report the result. A type is comparable when it
        /// implements <see cref="IComparable{T}"/> or <see cref="IComparable"/>, is an enum, or is a
        /// <see cref="Nullable{T}"/> of such a type. See semantics-cs.md 12.23 and 12.39.
        /// </remarks>
        /// <param name="preferSortedKeys">True to order the keys, when the key type allows it.</param>
        /// <param name="preferSortedValues">True to order the values of each key, when the value type allows it.</param>
        /// <returns>A new, empty multi-dictionary.</returns>
        /// <example>
        /// <code>
        /// var byDay = ReactiveMultiDictionary&lt;DateTime, string&gt;.Create(preferSortedKeys: true);
        /// Console.WriteLine(byDay.KeysSorted);   // True: DateTime is comparable
        /// </code>
        /// </example>
        public static ReactiveMultiDictionary<TKey, TValue> Create(bool preferSortedKeys = false, bool preferSortedValues = false)
            => new(preferSortedKeys && TypeHelpers.IsComparable(typeof(TKey)), 
                   preferSortedValues && TypeHelpers.IsComparable(typeof(TValue)));

        /// <summary>
        /// Creates an empty multi-dictionary, choosing for each side whether it is ordered and which comparers it uses.
        /// The <c>Create</c> methods are the usual way to make one.
        /// </summary>
        /// <param name="keysSorted">True to order the keys with <paramref name="keyOrder"/>; false to match them with <paramref name="keyEquality"/>.</param>
        /// <param name="valuesSorted">True to order the values with <paramref name="valueOrder"/>; false to match them with <paramref name="valueEquality"/>.</param>
        /// <param name="keyEquality">The equality comparer for unordered keys. Null means <see cref="EqualityComparer{T}.Default"/>.</param>
        /// <param name="keyOrder">The comparer for ordered keys. Null means <see cref="Comparer{T}.Default"/>.</param>
        /// <param name="valueEquality">The equality comparer for unordered values. Null means <see cref="EqualityComparer{T}.Default"/>.</param>
        /// <param name="valueOrder">The comparer for ordered values. Null means <see cref="Comparer{T}.Default"/>.</param>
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

        /// <summary>
        /// Creates a multi-dictionary that starts with the pairs of <paramref name="items"/>. Construction triggers nothing.
        /// </summary>
        /// <param name="items">The initial pairs.</param>
        /// <param name="keysSorted">True to order the keys with <paramref name="keyOrder"/>; false to match them with <paramref name="keyEquality"/>.</param>
        /// <param name="valuesSorted">True to order the values with <paramref name="valueOrder"/>; false to match them with <paramref name="valueEquality"/>.</param>
        /// <param name="keyEquality">The equality comparer for unordered keys. Null means <see cref="EqualityComparer{T}.Default"/>.</param>
        /// <param name="keyOrder">The comparer for ordered keys. Null means <see cref="Comparer{T}.Default"/>.</param>
        /// <param name="valueEquality">The equality comparer for unordered values. Null means <see cref="EqualityComparer{T}.Default"/>.</param>
        /// <param name="valueOrder">The comparer for ordered values. Null means <see cref="Comparer{T}.Default"/>.</param>
        /// <exception cref="ArgumentNullException"><paramref name="items"/> is null, or one of its keys is null.</exception>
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

        /// <summary>True when the keys are ordered, so they enumerate and diff in comparer order.</summary>
        /// <remarks>Use it after <see cref="Create(bool, bool)"/> to learn whether the preference was honoured. See semantics-cs.md 12.39.</remarks>
        public bool KeysSorted => _keysSorted;

        /// <summary>True when the values of each key are ordered, so they enumerate and diff in comparer order.</summary>
        /// <remarks>Use it after <see cref="Create(bool, bool)"/> to learn whether the preference was honoured. See semantics-cs.md 12.39.</remarks>
        public bool ValuesSorted => _valuesSorted;

        /// <summary>The number of pairs, counted over all keys.</summary>
        /// <remarks>Records a read on the whole multi-dictionary. Use <see cref="KeyCount"/> for the number of keys.
        /// See semantics-cs.md 12.44.</remarks>
        public int Count
        {
            get
            {
                RecordRead();
                lock (SyncRoot)
                    return _count;
            }
        }

        /// <summary>The number of keys.</summary>
        /// <remarks>Records a read on the whole multi-dictionary. See semantics-cs.md 12.44.</remarks>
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
        /// The current picture of all pairs. Read it to enumerate, or keep it to <c>Diff</c> against later.
        /// </summary>
        /// <remarks>
        /// Records a read on the whole multi-dictionary. The same picture object is returned until the contents change.
        /// See semantics-cs.md 12.41, 12.44 and 12.45.
        /// </remarks>
        public MultiDictVersion<TKey, TValue> Entries
        {
            get
            {
                RecordRead();
                lock (SyncRoot)
                    return CurrentLocked();
            }
        }

        /// <summary>The keys of the current picture, the same as <c>Entries.Keys</c>; in key order when <see cref="KeysSorted"/> is true.</summary>
        /// <remarks>Records a read on the whole multi-dictionary. See semantics-cs.md 12.44.</remarks>
        public IEnumerable<TKey> Keys => Entries.Keys;

        /// <summary>
        /// Tells whether <paramref name="key"/> holds at least one value. Inside a reaction, this subscribes to the
        /// presence of that key only.
        /// </summary>
        /// <remarks>The read is recorded also when the key is absent. Adding or removing values that keep the key present
        /// does not trigger it. See semantics-cs.md 12.44.</remarks>
        /// <param name="key">The key to look for.</param>
        /// <returns>True when the key is present.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
        public bool ContainsKey(TKey key)
        {
            RequireKey(key);
            return _map.ContainsKey(key);
        }

        /// <summary>
        /// Gets the values of <paramref name="key"/> as an immutable picture. Inside a reaction, this subscribes to the
        /// whole group of that key.
        /// </summary>
        /// <remarks>The read is recorded also when the key is absent: adding or removing the key, or any change to its
        /// values, triggers the reaction. Other keys do not. See semantics-cs.md 12.41 and 12.44.</remarks>
        /// <param name="key">The key to look up.</param>
        /// <param name="values">The values of the key, when the method returns true.</param>
        /// <returns>True when the key is present.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
        public bool TryGetValues(TKey key, out SetVersion<TValue> values)
        {
            RequireKey(key);
            return _map.TryGetValue(key, out values);
        }

        /// <summary>
        /// Tells whether the pair of <paramref name="key"/> and <paramref name="value"/> is present. Inside a reaction,
        /// this subscribes to the whole group of that key.
        /// </summary>
        /// <remarks>The read is recorded also when the key is absent. Any change to the values of that key triggers the
        /// reaction, including a change to a value other than <paramref name="value"/>. See semantics-cs.md 12.44.</remarks>
        /// <param name="key">The key.</param>
        /// <param name="value">The value.</param>
        /// <returns>True when the pair is present.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
        public bool Contains(TKey key, TValue value)
        {
            RequireKey(key);
            if (!_map.TryGetValue(key, out var group))
                return false;
            return group.Contains(value);
        }

        /// <summary>Adds the pair of <paramref name="key"/> and <paramref name="value"/> when it is absent.</summary>
        /// <remarks>An equal value already stored under the key stays in place. Records no read. See semantics-cs.md 12.40 and 12.43.</remarks>
        /// <param name="key">The key.</param>
        /// <param name="value">The value to add under the key.</param>
        /// <returns>True when the pair was added; false when it was present.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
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

        /// <summary>Removes <paramref name="key"/> with all its values.</summary>
        /// <remarks>Records no read. See semantics-cs.md 12.43.</remarks>
        /// <param name="key">The key to remove.</param>
        /// <returns>True when the key was removed; false when it was absent.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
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

        /// <summary>Removes the pair of <paramref name="key"/> and <paramref name="value"/>. The key leaves with its last value.</summary>
        /// <remarks>Records no read. See semantics-cs.md 12.38 and 12.43.</remarks>
        /// <param name="key">The key.</param>
        /// <param name="value">The value to remove from the key.</param>
        /// <returns>True when the pair was removed; false when it was absent.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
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

        /// <summary>Removes every pair.</summary>
        /// <remarks>On an empty multi-dictionary it publishes and triggers nothing. Records no read. See semantics-cs.md 12.43.</remarks>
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
        /// Makes the pairs equal to <paramref name="items"/> in one write. Use it to replace the whole contents, for example
        /// with the result of a query.
        /// </summary>
        /// <remarks>
        /// The stored instance of every pair already present stays. One picture is published. Whole-collection reads are
        /// triggered once, presence reads for keys added or removed, and group reads for keys whose values changed. Records
        /// no read. See semantics-cs.md 12.43.
        /// </remarks>
        /// <param name="items">The new pairs.</param>
        /// <returns>True when the contents changed.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="items"/> is null, or one of its keys is null.</exception>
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
        /// Executes <paramref name="changes"/> as a recipe, in one write. Use it to replay the <c>Diff</c> of one
        /// multi-dictionary on another.
        /// </summary>
        /// <remarks>
        /// <para><see cref="ChangeKind.Added"/> adds the pair and <see cref="ChangeKind.Removed"/> removes it, with the
        /// comparers of this multi-dictionary. The <c>Removed</c> steps run first, then the <c>Added</c> steps, each on the
        /// contents left by the steps before it.</para>
        /// <para>One picture is published. Whole-collection reads are triggered once, presence reads for keys added or
        /// removed, and group reads for keys whose values changed. Records no read. See semantics-cs.md 12.43.</para>
        /// </remarks>
        /// <param name="changes">The steps to execute, such as the result of <see cref="MultiDictVersion{TKey,TValue}.Diff"/>.</param>
        /// <returns>True when the contents changed.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="changes"/> is null, or a step has a null key.</exception>
        /// <exception cref="ReactiveException">A <c>Removed</c> step names an absent pair, an <c>Added</c> step a present
        /// pair, or a step has kind <see cref="ChangeKind.Updated"/>. The multi-dictionary is left unchanged.</exception>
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

        /// <summary>Enumerates the pairs of the current picture, key by key.</summary>
        /// <remarks>Records a read on the whole multi-dictionary. Ordered keys come in key order, and ordered values in
        /// value order within their key. See semantics-cs.md 12.44.</remarks>
        /// <returns>An enumerator over the current pairs.</returns>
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
    /// An immutable picture of the pairs of a <see cref="ReactiveMultiDictionary{TKey,TValue}"/>, as returned by
    /// <see cref="ReactiveMultiDictionary{TKey,TValue}.Entries"/>. Keep it across reaction runs and pass it to
    /// <see cref="Diff"/> later to learn which pairs changed in between.
    /// </summary>
    /// <remarks>
    /// A picture never changes, and reads on it record nothing. A picture keeps no older picture alive.
    /// See semantics-cs.md 12.11, 12.15 and 12.41.
    /// </remarks>
    /// <typeparam name="TKey">The key type.</typeparam>
    /// <typeparam name="TValue">The value type.</typeparam>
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

        /// <summary>The number of pairs in this picture. Records nothing.</summary>
        public int Count { get; }

        /// <summary>The number of keys in this picture. Records nothing.</summary>
        public int KeyCount => Groups.Count;

        /// <summary>The keys of this picture, in key order when the keys are ordered. Records nothing.</summary>
        public IEnumerable<TKey> Keys => Groups.Keys;

        /// <summary>Tells whether this picture holds <paramref name="key"/>. Records nothing.</summary>
        /// <param name="key">The key to look for.</param>
        /// <returns>True when the key is present.</returns>
        public bool ContainsKey(TKey key) => Groups.ContainsKey(key);

        /// <summary>Tells whether this picture holds the pair of <paramref name="key"/> and <paramref name="value"/>. Records nothing.</summary>
        /// <param name="key">The key.</param>
        /// <param name="value">The value.</param>
        /// <returns>True when the pair is present.</returns>
        public bool Contains(TKey key, TValue value)
        {
            if (!Groups.TryGetValue(key, out var group))
                return false;
            return group.Contains(value);
        }

        /// <summary>Gets the values of <paramref name="key"/> in this picture, as a <see cref="SetVersion{T}"/>. Records nothing.</summary>
        /// <param name="key">The key to look up.</param>
        /// <param name="values">The values of the key, when the method returns true.</param>
        /// <returns>True when the key is present.</returns>
        public bool TryGetValues(TKey key, out SetVersion<TValue> values) =>
            Groups.TryGetValue(key, out values);

        /// <summary>
        /// Returns the net pair changes from <paramref name="previous"/> to this picture.
        /// </summary>
        /// <remarks>
        /// <para>Each change is <see cref="ChangeKind.Added"/> or <see cref="ChangeKind.Removed"/>, with its key and value.
        /// A pair present in both pictures is no change. When a key holds an equal value as a different instance of a
        /// reference type, the old instance is <c>Removed</c> and the new one <c>Added</c>. The changes follow the
        /// enumeration order of the pictures.</para>
        /// <para>Diff changes neither picture and does not mark either as seen. See semantics-cs.md 12.42 and 12.44.</para>
        /// </remarks>
        /// <param name="previous">An earlier picture of the same multi-dictionary. Null counts as empty.</param>
        /// <returns>The changes, or an empty array when the pictures hold the same pairs.</returns>
        /// <exception cref="ReactiveException"><paramref name="previous"/> is a picture of another multi-dictionary.</exception>
        /// <example>
        /// <code>
        /// MultiDictVersion&lt;string, string&gt; seen = null;
        /// reactor.Add(() =&gt;
        /// {
        ///     var current = tags.Entries;
        ///     foreach (var change in current.Diff(seen))
        ///         Console.WriteLine($"{change.Kind} {change.Key} → {change.Value}");
        ///     seen = current;
        /// });
        /// </code>
        /// </example>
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

        /// <summary>Enumerates the pairs of this picture, key by key. Records nothing.</summary>
        /// <returns>An enumerator over the pairs.</returns>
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
