using System.Collections;
using System.Collections.Generic;

namespace Fluorine
{
    /// <summary>
    /// A reactive dictionary: reactions can depend on the whole dictionary, on the presence of one key, or on
    /// the value of one key, and every change publishes an immutable picture. Create one with
    /// <see cref="Create(bool)"/> or one of the other <c>Create</c> overloads.
    /// </summary>
    /// <remarks>
    /// <para>A dictionary is a <see cref="ReactiveHashedDictionary{TKey,TValue}"/>, with no order, matching keys by
    /// an equality comparer, or a <see cref="ReactiveSortedDictionary{TKey,TValue}"/>, which enumerates and diffs
    /// in key comparer order. Both behave the same otherwise.</para>
    /// <para><see cref="Entries"/>, <see cref="Count"/>, <see cref="Keys"/>, <see cref="Values"/> and enumeration
    /// record a read on the whole dictionary; <see cref="ContainsKey"/> on the presence of one key;
    /// <see cref="TryGetValue"/> and the indexer getter on the value of one key. Values are compared as register
    /// values, with <see cref="object.Equals(object, object)"/>, so writing an equal value changes nothing and
    /// triggers nothing. A write that changes the contents publishes one new picture atomically. Writes record
    /// no read. A null key throws <see cref="System.ArgumentNullException"/>; a null value is allowed. Reading and
    /// writing can be done from any thread, and creating a dictionary needs no scheduler.
    /// See semantics-cs.md 12.1–12.17 and 12.23.</para>
    /// </remarks>
    /// <typeparam name="TKey">The key type.</typeparam>
    /// <typeparam name="TValue">The value type.</typeparam>
    /// <example>
    /// <code>
    /// var scores = ReactiveDictionary&lt;string, int&gt;.Create();
    /// reactor.Add(() =&gt;
    /// {
    ///     if (scores.TryGetValue("Ada", out var score))   // depends on "Ada" only
    ///         label.Text = score.ToString();
    /// });
    /// scores["Ada"] = 10;    // the reaction runs again
    /// scores["Bob"] = 7;     // it does not
    /// </code>
    /// </example>
    public abstract class ReactiveDictionary<TKey, TValue> : Register, IEnumerable<KeyValuePair<TKey, TValue>>
    {
        /// <summary>
        /// The current picture of the dictionary. Read it to enumerate the entries, or keep it to <c>Diff</c> against later.
        /// </summary>
        /// <remarks>Records a read on the whole dictionary: every write that changes the contents triggers the
        /// reaction. See semantics-cs.md 12.10 and 12.12.</remarks>
        public abstract DictionaryVersion<TKey, TValue> Entries { get; }
        /// <summary>The number of keys.</summary>
        /// <remarks>Records a read on the whole dictionary. See semantics-cs.md 12.10.</remarks>
        public abstract int Count { get; }
        /// <summary>
        /// Gets the value of <paramref name="key"/>, or adds or replaces it. Reading it inside a reaction subscribes
        /// to the value of that one key.
        /// </summary>
        /// <remarks>
        /// <para>The getter records a read on the value of that key, also when it is absent, and then throws for an
        /// absent key. Adding or removing the key, or changing its value, triggers the reaction; other keys do
        /// not.</para>
        /// <para>The setter writes like <see cref="SetValue(TKey, TValue)"/>: an equal value changes nothing, and
        /// replacing a value keeps the stored key instance. See semantics-cs.md 12.5, 12.6 and 12.9.</para>
        /// </remarks>
        /// <param name="key">The key.</param>
        /// <exception cref="System.ArgumentNullException"><paramref name="key"/> is null.</exception>
        /// <exception cref="KeyNotFoundException">The getter is called for an absent key, after recording the read.</exception>
        public abstract TValue this[TKey key] { get; set; }
        /// <summary>The keys of the current picture, the same as <c>Entries.Keys</c>.</summary>
        /// <remarks>Records a read on the whole dictionary, as <see cref="Entries"/> does. A sorted dictionary yields
        /// its keys in comparer order. See semantics-cs.md 12.10 and 12.25.</remarks>
        public abstract IEnumerable<TKey> Keys { get; }
        /// <summary>The values of the current picture, the same as <c>Entries.Values</c>.</summary>
        /// <remarks>Records a read on the whole dictionary, as <see cref="Entries"/> does. A sorted dictionary yields
        /// its values in key order. See semantics-cs.md 12.10 and 12.25.</remarks>
        public abstract IEnumerable<TValue> Values { get; }
        /// <summary>
        /// Tells whether <paramref name="key"/> is present. Inside a reaction, this subscribes to the presence of that
        /// one key only.
        /// </summary>
        /// <remarks>
        /// The read is recorded also when the key is absent. Adding or removing the key, including through
        /// <see cref="Clear"/>, triggers the reaction; replacing its value and other keys do not.
        /// See semantics-cs.md 12.8.
        /// </remarks>
        /// <param name="key">The key to look for.</param>
        /// <returns>True when the key is present.</returns>
        /// <exception cref="System.ArgumentNullException"><paramref name="key"/> is null.</exception>
        public abstract bool ContainsKey(TKey key);
        /// <summary>
        /// Gets the value of <paramref name="key"/> when it is present. Inside a reaction, this subscribes to the
        /// value of that one key.
        /// </summary>
        /// <remarks>
        /// The read is recorded also when the key is absent. Adding or removing the key, or changing its value,
        /// triggers the reaction; other keys do not. See semantics-cs.md 12.9.
        /// </remarks>
        /// <param name="key">The key to look up.</param>
        /// <param name="value">The value, when the method returns true.</param>
        /// <returns>True when the key is present.</returns>
        /// <exception cref="System.ArgumentNullException"><paramref name="key"/> is null.</exception>
        public abstract bool TryGetValue(TKey key, out TValue value);
        /// <summary>
        /// Adds <paramref name="key"/> with <paramref name="value"/> when the key is absent.
        /// </summary>
        /// <remarks>When the key is present, its value stays as it is and nothing is triggered. Records no read.
        /// See semantics-cs.md 12.5.</remarks>
        /// <param name="key">The key to add.</param>
        /// <param name="value">Its value.</param>
        /// <returns>True when the key was added; false when it was present.</returns>
        /// <exception cref="System.ArgumentNullException"><paramref name="key"/> is null.</exception>
        public abstract bool Add(TKey key, TValue value);
        /// <summary>
        /// Adds <paramref name="key"/> or replaces its value, and tells whether the contents changed.
        /// </summary>
        /// <remarks>
        /// An equal value stores nothing and triggers nothing. Replacing a value keeps the stored key instance and
        /// triggers the value reads of that key and the whole-dictionary reads. Records no read.
        /// See semantics-cs.md 12.5 and 12.6.
        /// </remarks>
        /// <param name="key">The key.</param>
        /// <param name="value">The value to store.</param>
        /// <returns>True when the contents changed.</returns>
        /// <exception cref="System.ArgumentNullException"><paramref name="key"/> is null.</exception>
        public abstract bool SetValue(TKey key, TValue value);
        /// <summary>
        /// Writes like <see cref="SetValue(TKey, TValue)"/>, and hands back the value it replaced, for example to dispose it.
        /// </summary>
        /// <remarks>
        /// <paramref name="oldValue"/> is read without recording: use it to release the old value, not for control
        /// flow in a reaction. See semantics-cs.md 12.5.
        /// </remarks>
        /// <param name="key">The key.</param>
        /// <param name="value">The value to store.</param>
        /// <param name="oldValue">The value stored before the call, or <c>default(TValue)</c> when the key was absent.</param>
        /// <returns>True when the contents changed.</returns>
        /// <exception cref="System.ArgumentNullException"><paramref name="key"/> is null.</exception>
        public abstract bool SetValue(TKey key, TValue value, out TValue oldValue);
        /// <summary>
        /// Removes <paramref name="key"/> and its value when the key is present.
        /// </summary>
        /// <remarks>Records no read. See semantics-cs.md 12.5.</remarks>
        /// <param name="key">The key to remove.</param>
        /// <returns>True when the key was removed; false when it was absent.</returns>
        /// <exception cref="System.ArgumentNullException"><paramref name="key"/> is null.</exception>
        public abstract bool Remove(TKey key);
        /// <summary>
        /// Removes every key.
        /// </summary>
        /// <remarks>
        /// It triggers whole-dictionary reads and the presence and value reads of the keys that were there. On an
        /// empty dictionary it triggers nothing. Records no read. See semantics-cs.md 12.5 and 12.8.
        /// </remarks>
        public abstract void Clear();
        /// <summary>
        /// Executes <paramref name="changes"/> as a recipe, in one write. Use it to replay the <c>Diff</c> of one
        /// dictionary on another, for example to keep a mirror in sync.
        /// </summary>
        /// <remarks>
        /// <para><see cref="ChangeKind.Added"/> adds the key, <see cref="ChangeKind.Removed"/> removes it, and
        /// <see cref="ChangeKind.Updated"/> stores the given <see cref="DictChange{TKey,TValue}.Value"/>. Every step
        /// uses the key comparer of this dictionary. The <c>Removed</c> steps run first, then the <c>Added</c>
        /// steps, then the <c>Updated</c> steps, each on the contents left by the steps before it.</para>
        /// <para>One picture is published. Whole-dictionary reads are triggered once, presence reads for keys added
        /// or removed, and value reads for keys added, removed or changed. Records no read.
        /// See semantics-cs.md 12.17.</para>
        /// </remarks>
        /// <param name="changes">The steps to execute, such as the result of <see cref="DictionaryVersion{TKey,TValue}.Diff"/>.</param>
        /// <returns>True when the contents changed.</returns>
        /// <exception cref="System.ArgumentNullException"><paramref name="changes"/> is null, or a step has a null key.</exception>
        /// <exception cref="ReactiveException">A <c>Removed</c> or <c>Updated</c> step names an absent key, or an
        /// <c>Added</c> step a present one. The dictionary is left unchanged.</exception>
        public abstract bool Apply(IEnumerable<DictChange<TKey, TValue>> changes);
        /// <summary>Enumerates the entries of the current picture, <see cref="Entries"/>.</summary>
        /// <remarks>Records a read on the whole dictionary. See semantics-cs.md 12.10.</remarks>
        /// <returns>An enumerator over the current entries.</returns>
        public abstract IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        
        /// <summary>
        /// Creates an empty <see cref="ReactiveHashedDictionary{TKey,TValue}"/> that matches keys with <paramref name="comparer"/>.
        /// </summary>
        /// <remarks>
        /// A hash code must stay stable while its key is present. A type such as <see cref="System.StringComparer"/>
        /// implements both comparer interfaces; cast it to pick this overload. See semantics-cs.md 12.2 and 12.23.
        /// </remarks>
        /// <param name="comparer">The equality comparer for the keys.</param>
        /// <returns>A new, empty hashed dictionary.</returns>
        public static ReactiveDictionary<TKey, TValue> Create(IEqualityComparer<TKey> comparer) => new ReactiveHashedDictionary<TKey, TValue>(comparer);
        /// <summary>
        /// Creates an empty <see cref="ReactiveSortedDictionary{TKey,TValue}"/> that orders and matches keys with
        /// <paramref name="comparer"/>.
        /// </summary>
        /// <remarks>
        /// Ordering replaces <c>Equals</c> and <c>GetHashCode</c> for the keys. A comparison result must stay stable
        /// while the key is present. Null means <see cref="Comparer{T}.Default"/>. See semantics-cs.md 12.23 and 12.24.
        /// </remarks>
        /// <param name="comparer">The comparer for the keys.</param>
        /// <returns>A new, empty sorted dictionary.</returns>
        /// <example>
        /// <code>
        /// var byName = ReactiveDictionary&lt;string, int&gt;.Create((IComparer&lt;string&gt;)StringComparer.OrdinalIgnoreCase);
        /// </code>
        /// </example>
        public static ReactiveDictionary<TKey, TValue> Create(IComparer<TKey> comparer) => new ReactiveSortedDictionary<TKey, TValue>(comparer);

        /// <summary>
        /// Creates an empty dictionary with the default comparer of <typeparamref name="TKey"/>: sorted when
        /// <paramref name="preferSorting"/> is true and <typeparamref name="TKey"/> is comparable, hashed otherwise.
        /// This is the everyday way to make a dictionary.
        /// </summary>
        /// <remarks>
        /// <paramref name="preferSorting"/> is a preference. When <typeparamref name="TKey"/> is not comparable, the
        /// result is quietly a <see cref="ReactiveHashedDictionary{TKey,TValue}"/>. A type is comparable when it
        /// implements <see cref="System.IComparable{T}"/> or <see cref="System.IComparable"/>, is an enum, or is a
        /// <see cref="System.Nullable{T}"/> of such a type. See semantics-cs.md 12.23.
        /// </remarks>
        /// <param name="preferSorting">True to get a dictionary that enumerates and diffs in key order, when the key type allows it.</param>
        /// <returns>A new, empty dictionary.</returns>
        /// <example>
        /// <code>
        /// var scores = ReactiveDictionary&lt;string, int&gt;.Create();
        /// var byDate = ReactiveDictionary&lt;DateTime, string&gt;.Create(preferSorting: true);
        /// </code>
        /// </example>
        public static ReactiveDictionary<TKey, TValue> Create(bool preferSorting = false)
            => preferSorting && TypeHelpers.IsComparable(typeof(TKey)) 
                ? new ReactiveSortedDictionary<TKey, TValue>() 
                : new ReactiveHashedDictionary<TKey, TValue>();
    }

    /// <summary>
    /// An immutable picture of the entries of a <see cref="ReactiveDictionary{TKey,TValue}"/>, as returned by
    /// <see cref="ReactiveDictionary{TKey,TValue}.Entries"/>. Keep it across reaction runs and pass it to
    /// <see cref="Diff"/> later to learn what changed in between.
    /// </summary>
    /// <remarks>
    /// A picture never changes. Reads on it record nothing. A picture keeps no older picture alive. Each
    /// dictionary has its own concrete picture type. See semantics-cs.md 12.1, 12.11, 12.12 and 12.15.
    /// </remarks>
    /// <typeparam name="TKey">The key type.</typeparam>
    /// <typeparam name="TValue">The value type.</typeparam>
    public abstract class DictionaryVersion<TKey, TValue> : IReadOnlyDictionary<TKey, TValue>
    {
        /// <summary>
        /// Returns the net changes from <paramref name="previous"/> to this picture. Use it in a reaction to process
        /// only the keys that changed since the picture it handled last.
        /// </summary>
        /// <remarks>
        /// <para>A change is <see cref="ChangeKind.Added"/>, <see cref="ChangeKind.Removed"/> or
        /// <see cref="ChangeKind.Updated"/>, with <see cref="DictChange{TKey,TValue}.Key"/>,
        /// <see cref="DictChange{TKey,TValue}.Value"/> and <see cref="DictChange{TKey,TValue}.PreviousValue"/>. A sorted
        /// dictionary yields the changes in key order.</para>
        /// <para>Diff changes neither picture and does not mark either of them as seen; store this picture yourself.
        /// The result can be passed to <see cref="ReactiveDictionary{TKey,TValue}.Apply"/> of another dictionary.
        /// See semantics-cs.md 12.13 and 12.25.</para>
        /// </remarks>
        /// <param name="previous">An earlier picture of the same dictionary. Null counts as empty.</param>
        /// <returns>The changes, or an empty array when the pictures hold the same entries.</returns>
        /// <exception cref="ReactiveException"><paramref name="previous"/> is a picture of another dictionary.</exception>
        /// <example>
        /// <code>
        /// DictionaryVersion&lt;string, int&gt; seen = null;
        /// reactor.Add(() =&gt;
        /// {
        ///     var current = scores.Entries;
        ///     foreach (var change in current.Diff(seen))
        ///         Console.WriteLine($"{change.Kind} {change.Key} = {change.Value}");
        ///     seen = current;
        /// });
        /// </code>
        /// </example>
        public abstract DictChange<TKey, TValue>[] Diff(DictionaryVersion<TKey, TValue> previous);
        /// <summary>Enumerates the entries of this picture. A sorted dictionary enumerates in key order. Records nothing.</summary>
        /// <returns>An enumerator over the entries.</returns>
        public abstract IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        /// <summary>The number of keys in this picture. Records nothing.</summary>
        public abstract int Count { get; }
        /// <summary>Tells whether this picture holds <paramref name="key"/>. Records nothing.</summary>
        /// <param name="key">The key to look for.</param>
        /// <returns>True when the key is present.</returns>
        /// <exception cref="System.ArgumentNullException"><paramref name="key"/> is null.</exception>
        public abstract bool ContainsKey(TKey key);
        /// <summary>Gets the value of <paramref name="key"/> in this picture. Records nothing.</summary>
        /// <param name="key">The key to look up.</param>
        /// <param name="value">The value, when the method returns true.</param>
        /// <returns>True when the key is present.</returns>
        /// <exception cref="System.ArgumentNullException"><paramref name="key"/> is null.</exception>
        public abstract bool TryGetValue(TKey key, out TValue value);
        /// <summary>The value of <paramref name="key"/> in this picture. Records nothing.</summary>
        /// <param name="key">The key.</param>
        /// <exception cref="System.ArgumentNullException"><paramref name="key"/> is null.</exception>
        /// <exception cref="KeyNotFoundException">The key is absent.</exception>
        public abstract TValue this[TKey key] { get; }
        /// <summary>The keys of this picture. A sorted dictionary yields them in comparer order. Records nothing.</summary>
        public abstract IEnumerable<TKey> Keys { get; }
        /// <summary>The values of this picture, in the order of <see cref="Keys"/>. Records nothing.</summary>
        public abstract IEnumerable<TValue> Values { get; }
    }
    
    /// <summary>
    /// One change between two pictures of a dictionary, as returned by
    /// <see cref="DictionaryVersion{TKey,TValue}.Diff"/> and accepted by <see cref="ReactiveDictionary{TKey,TValue}.Apply"/>.
    /// </summary>
    /// <remarks>See semantics-cs.md 12.13 and 12.17.</remarks>
    /// <typeparam name="TKey">The key type.</typeparam>
    /// <typeparam name="TValue">The value type.</typeparam>
    /// <param name="kind">What happened to the key.</param>
    /// <param name="key">The key.</param>
    /// <param name="value">The new value, or for <see cref="ChangeKind.Removed"/> the value that left.</param>
    /// <param name="previousValue">The replaced value, for <see cref="ChangeKind.Updated"/>.</param>
    public readonly struct DictChange<TKey,TValue>(ChangeKind kind, TKey key, TValue value, TValue previousValue)
    {
        /// <summary>What happened to the key: added, removed or updated.</summary>
        public ChangeKind Kind { get; } = kind;
        /// <summary>The key that changed.</summary>
        public TKey Key { get; } = key;
        /// <summary>The new value for <see cref="ChangeKind.Added"/> and <see cref="ChangeKind.Updated"/>; the value that left for <see cref="ChangeKind.Removed"/>.</summary>
        public TValue Value { get; } = value;
        /// <summary>The replaced value for <see cref="ChangeKind.Updated"/>; <c>default(TValue)</c> otherwise.</summary>
        public TValue PreviousValue { get; } = previousValue;
    }
    
    sealed class DictionarySignal<TKey>
    {
        public LockedUnregister<TKey> Presence;
        public LockedUnregister<TKey> Value;
    }
}
