using System.Collections;
using System.Collections.Generic;

namespace Fluorine
{
    /// <summary>
    /// An immutable picture of the members of a <see cref="ReactiveSet{T}"/>, as returned by
    /// <see cref="ReactiveSet{T}.Values"/>. Keep it across reaction runs and pass it to <see cref="Diff"/> later
    /// to learn what changed in between.
    /// </summary>
    /// <remarks>
    /// A picture never changes. Reads on it record nothing, so holding and enumerating it subscribes nothing
    /// further. A picture keeps no older picture alive. Each set has its own concrete picture type.
    /// See semantics-cs.md 12.1, 12.11, 12.12 and 12.15.
    /// </remarks>
    /// <typeparam name="T">The element type.</typeparam>
    public abstract class SetVersion<T>: IReadOnlyCollection<T>
    {
        /// <summary>
        /// Tells whether this picture holds <paramref name="item"/>, using the comparer of its set.
        /// </summary>
        /// <remarks>Records nothing. See semantics-cs.md 12.11 and 12.12.</remarks>
        /// <param name="item">The element to look for.</param>
        /// <returns>True when the picture holds the element.</returns>
        public abstract bool Contains(T item);
        /// <summary>
        /// Returns the net changes from <paramref name="previous"/> to this picture. Use it in a reaction to
        /// process only what changed since the picture it handled last.
        /// </summary>
        /// <remarks>
        /// <para>A change is <see cref="ChangeKind.Added"/> or <see cref="ChangeKind.Removed"/> with its
        /// <see cref="SetChange{T}.Item"/>, or <see cref="ChangeKind.Updated"/> when both pictures hold the element as
        /// different instances of a reference type: <see cref="SetChange{T}.Item"/> is then the instance in this
        /// picture and <see cref="SetChange{T}.Previous"/> the one in <paramref name="previous"/>. A sorted set
        /// yields the changes in comparer order.</para>
        /// <para>Diff changes neither picture and does not mark either of them as seen; store this picture
        /// yourself. The result can be passed to <see cref="ReactiveSet{T}.Apply"/> of another set.
        /// See semantics-cs.md 12.13 and 12.25.</para>
        /// </remarks>
        /// <param name="previous">An earlier picture of the same set. Null counts as empty.</param>
        /// <returns>The changes, or an empty array when the pictures hold the same members.</returns>
        /// <exception cref="ReactiveException"><paramref name="previous"/> is a picture of another set.</exception>
        /// <example>
        /// <code>
        /// SetVersion&lt;string&gt; seen = null;
        /// reactor.Add(() =&gt;
        /// {
        ///     var current = tags.Values;
        ///     foreach (var change in current.Diff(seen))
        ///         Console.WriteLine($"{change.Kind} {change.Item}");
        ///     seen = current;
        /// });
        /// </code>
        /// </example>
        public abstract SetChange<T>[] Diff(SetVersion<T> previous);
        /// <summary>The number of elements in this picture. Records nothing.</summary>
        public abstract int Count { get; }
        /// <summary>
        /// Enumerates the elements of this picture. A sorted set enumerates in comparer order; a hashed set in no
        /// specified order.
        /// </summary>
        /// <remarks>Records nothing. See semantics-cs.md 12.25.</remarks>
        /// <returns>An enumerator over the elements.</returns>
        public abstract IEnumerator<T> GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
    
    /// <summary>
    /// The kind of one entry in the result of <c>Diff</c> on a set, dictionary or multi-dictionary picture, and
    /// of one step for <c>Apply</c>.
    /// </summary>
    /// <remarks>See semantics-cs.md 12.13, 12.16, 12.17, 12.42 and 12.43.</remarks>
    public enum ChangeKind
    {
        /// <summary>The element, key or pair is in the newer picture and not in the older one. <c>Apply</c> adds it.</summary>
        Added,
        /// <summary>The element, key or pair is in the older picture and not in the newer one. <c>Apply</c> removes it.</summary>
        Removed,
        /// <summary>
        /// Both pictures hold the element or key, with a different instance (set) or a different value (dictionary).
        /// <c>Apply</c> stores the new instance or value.
        /// </summary>
        Updated
    }

    /// <summary>
    /// One change between two pictures of a set, as returned by <see cref="SetVersion{T}.Diff"/> and accepted by
    /// <see cref="ReactiveSet{T}.Apply"/>.
    /// </summary>
    /// <remarks>See semantics-cs.md 12.13 and 12.16.</remarks>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="kind">What happened to the element.</param>
    /// <param name="item">The added instance, the removed instance, or the instance now stored.</param>
    /// <param name="previous">The instance that was stored, for <see cref="ChangeKind.Updated"/>.</param>
    public readonly struct SetChange<T>(ChangeKind kind, T item, T previous)
    {
        /// <summary>
        /// Creates an <see cref="ChangeKind.Added"/> or <see cref="ChangeKind.Removed"/> change, with
        /// <see cref="Previous"/> left at <c>default(T)</c>. Use it to build a recipe for <see cref="ReactiveSet{T}.Apply"/>.
        /// </summary>
        /// <param name="kind">What happens to the element.</param>
        /// <param name="item">The element.</param>
        public SetChange(ChangeKind kind, T item) : this(kind, item, default)
        {
        }

        /// <summary>What happened to the element: added, removed or updated.</summary>
        public ChangeKind Kind { get; } = kind;

        /// <summary>The added instance, the removed instance, or for <see cref="ChangeKind.Updated"/> the instance now stored.</summary>
        public T Item { get; } = item;

        /// <summary>
        /// The instance that was stored, when <see cref="Kind"/> is <see cref="ChangeKind.Updated"/>; otherwise <c>default(T)</c>.
        /// </summary>
        public T Previous { get; } = previous;
    }
    
    /// <summary>
    /// A reactive set: reactions can depend on the whole set or on the presence of one element, and every
    /// change publishes an immutable picture. Create one with <see cref="Create(bool)"/> or one of the other
    /// <c>Create</c> overloads.
    /// </summary>
    /// <remarks>
    /// <para>A set is a <see cref="ReactiveHashedSet{T}"/>, with no order, matched by an equality comparer, or a
    /// <see cref="ReactiveSortedSet{T}"/>, which enumerates and diffs in comparer order. Both behave the same
    /// otherwise.</para>
    /// <para>Reading <see cref="Values"/>, <see cref="Count"/> or enumerating the set records a read on the whole
    /// set; <see cref="Contains"/> records a read on the presence of one element. A write that changes the
    /// contents publishes one new picture atomically and triggers the matching reads; a write that changes
    /// nothing triggers nothing. Writes record no read. A set accepts null as an element. Reading and writing
    /// can be done from any thread, and creating a set needs no scheduler.
    /// See semantics-cs.md 12.1–12.16 and 12.23.</para>
    /// </remarks>
    /// <typeparam name="T">The element type.</typeparam>
    /// <example>
    /// <code>
    /// var tags = ReactiveSet&lt;string&gt;.Create();
    /// reactor.Add(() =&gt; badge.Visible = tags.Contains("urgent"));   // only "urgent" matters
    /// reactor.Add(() =&gt; countLabel.Text = tags.Count.ToString());    // every change matters
    /// tags.Add("urgent");
    /// tags.Set(new[] { "home", "urgent" });
    /// </code>
    /// </example>
    public abstract class ReactiveSet<T> : Register,  IEnumerable<T>
    {
        /// <summary>
        /// The current picture of the set. Read it to enumerate the members, or keep it to <c>Diff</c> against later.
        /// </summary>
        /// <remarks>
        /// Records a read on the whole set: every write that changes the contents triggers the reaction. The same
        /// picture object is returned until the contents change. See semantics-cs.md 12.10 and 12.12.
        /// </remarks>
        public abstract SetVersion<T> Values { get; }
        /// <summary>The number of elements.</summary>
        /// <remarks>Records a read on the whole set. See semantics-cs.md 12.10.</remarks>
        public abstract int Count { get; }
        /// <summary>
        /// Tells whether <paramref name="item"/> is in the set. Inside a reaction, this subscribes to the presence of
        /// that one element only.
        /// </summary>
        /// <remarks>
        /// The read is recorded also when the element is absent. Adding or removing the element, including through
        /// <see cref="Clear"/>, triggers the reaction; other elements do not. See semantics-cs.md 12.8.
        /// </remarks>
        /// <param name="item">The element to look for.</param>
        /// <returns>True when the set holds the element.</returns>
        public abstract bool Contains(T item);
        /// <summary>
        /// Adds <paramref name="item"/> when it is absent.
        /// </summary>
        /// <remarks>
        /// When the element is present, the stored instance stays and nothing is triggered. Records no read.
        /// See semantics-cs.md 12.4, 12.6 and 12.27.
        /// </remarks>
        /// <param name="item">The element to add.</param>
        /// <returns>True when the element was added; false when it was present.</returns>
        public abstract bool Add(T item);
        /// <summary>
        /// Removes <paramref name="item"/> when it is present.
        /// </summary>
        /// <remarks>Records no read. See semantics-cs.md 12.4.</remarks>
        /// <param name="item">The element to remove.</param>
        /// <returns>True when the element was removed; false when it was absent.</returns>
        public abstract bool Remove(T item);
        /// <summary>
        /// Removes every element.
        /// </summary>
        /// <remarks>
        /// It triggers whole-set reads and the presence reads of the elements that were there. On an empty set it
        /// triggers nothing. Records no read. See semantics-cs.md 12.4 and 12.8.
        /// </remarks>
        public abstract void Clear();
        /// <summary>
        /// Makes the contents equal to <paramref name="items"/> in one write. Use it to replace the whole set, for
        /// example with the result of a query.
        /// </summary>
        /// <remarks>
        /// The stored instance of an element already present stays. One picture is published. Whole-set reads are
        /// triggered once, and presence reads only for elements added or removed. Records no read.
        /// See semantics-cs.md 12.4.
        /// </remarks>
        /// <param name="items">The new contents.</param>
        /// <returns>True when the contents changed.</returns>
        /// <exception cref="System.ArgumentNullException"><paramref name="items"/> is null.</exception>
        public abstract bool Set(IEnumerable<T> items);
        /// <summary>
        /// Executes <paramref name="changes"/> as a recipe, in one write. Use it to replay the <c>Diff</c> of one set
        /// on another set, for example to keep a mirror in sync.
        /// </summary>
        /// <remarks>
        /// <para><see cref="ChangeKind.Added"/> adds the item, <see cref="ChangeKind.Removed"/> removes it, and
        /// <see cref="ChangeKind.Updated"/> stores the given <see cref="SetChange{T}.Item"/> in place of the stored
        /// instance. Every step uses the comparer of this set, whatever set the changes came from. The
        /// <c>Removed</c> steps run first, then the <c>Added</c> steps, then the <c>Updated</c> steps, each on the
        /// contents left by the steps before it.</para>
        /// <para>One picture is published. Whole-set reads are triggered once, and presence reads only for elements
        /// added or removed. Records no read. See semantics-cs.md 12.16.</para>
        /// </remarks>
        /// <param name="changes">The steps to execute, such as the result of <see cref="SetVersion{T}.Diff"/>.</param>
        /// <returns>True when the contents changed.</returns>
        /// <exception cref="System.ArgumentNullException"><paramref name="changes"/> is null.</exception>
        /// <exception cref="ReactiveException">A <c>Removed</c> or <c>Updated</c> step names an absent element, or an
        /// <c>Added</c> step a present one. The set is left unchanged.</exception>
        /// <example>
        /// <code>
        /// var source = ReactiveSet&lt;string&gt;.Create();
        /// var mirror = ReactiveSet&lt;string&gt;.Create(preferSorting: true);
        /// SetVersion&lt;string&gt; seen = null;
        /// reactor.Add(() =&gt;
        /// {
        ///     var current = source.Values;
        ///     mirror.Apply(current.Diff(seen));
        ///     seen = current;
        /// });
        /// </code>
        /// </example>
        public abstract bool Apply(IEnumerable<SetChange<T>> changes);

        /// <summary>
        /// Enumerates the current picture, <see cref="Values"/>.
        /// </summary>
        /// <remarks>Records a read on the whole set, as <see cref="Values"/> does. See semantics-cs.md 12.10.</remarks>
        /// <returns>An enumerator over the current elements.</returns>
        public abstract IEnumerator<T> GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        /// <summary>
        /// Creates an empty <see cref="ReactiveHashedSet{T}"/> that matches elements with <paramref name="comparer"/>.
        /// </summary>
        /// <remarks>
        /// A hash code must stay stable while its element is present. A type such as
        /// <see cref="System.StringComparer"/> implements both comparer interfaces; cast it to pick this overload.
        /// See semantics-cs.md 12.2 and 12.23.
        /// </remarks>
        /// <param name="comparer">The equality comparer for the elements.</param>
        /// <returns>A new, empty hashed set.</returns>
        /// <example>
        /// <code>
        /// var names = ReactiveSet&lt;string&gt;.Create((IEqualityComparer&lt;string&gt;)StringComparer.OrdinalIgnoreCase);
        /// </code>
        /// </example>
        public static ReactiveSet<T> Create(IEqualityComparer<T> comparer) => new ReactiveHashedSet<T>(comparer);
        /// <summary>
        /// Creates an empty <see cref="ReactiveSortedSet{T}"/> that orders and matches elements with
        /// <paramref name="comparer"/>.
        /// </summary>
        /// <remarks>
        /// Ordering replaces <c>Equals</c> and <c>GetHashCode</c>: two elements the comparer reports as zero are the
        /// same element. A comparison result must stay stable while the element is present. Null means
        /// <see cref="Comparer{T}.Default"/>. See semantics-cs.md 12.23 and 12.24.
        /// </remarks>
        /// <param name="comparer">The comparer for the elements.</param>
        /// <returns>A new, empty sorted set.</returns>
        /// <example>
        /// <code>
        /// var ranked = ReactiveSet&lt;string&gt;.Create((IComparer&lt;string&gt;)StringComparer.OrdinalIgnoreCase);
        /// </code>
        /// </example>
        public static ReactiveSet<T> Create(IComparer<T> comparer) => new ReactiveSortedSet<T>(comparer);

        /// <summary>
        /// Creates an empty set with the default comparer of <typeparamref name="T"/>: sorted when
        /// <paramref name="preferSorting"/> is true and <typeparamref name="T"/> is comparable, hashed otherwise.
        /// This is the everyday way to make a set.
        /// </summary>
        /// <remarks>
        /// <para><paramref name="preferSorting"/> is a preference. When <typeparamref name="T"/> is not comparable,
        /// the result is quietly a <see cref="ReactiveHashedSet{T}"/>, so code that needs order should test for
        /// <see cref="ReactiveSortedSet{T}"/> or use <see cref="Create(IComparer{T})"/>. A type is comparable when it
        /// implements <see cref="System.IComparable{T}"/> or <see cref="System.IComparable"/>, is an enum, or is a
        /// <see cref="System.Nullable{T}"/> of such a type.</para>
        /// <para>The sorted set uses <see cref="Comparer{T}.Default"/>, the hashed set
        /// <see cref="EqualityComparer{T}.Default"/>. See semantics-cs.md 12.23.</para>
        /// </remarks>
        /// <param name="preferSorting">True to get a set that enumerates and diffs in order, when the type allows it.</param>
        /// <returns>A new, empty set.</returns>
        /// <example>
        /// <code>
        /// var ids = ReactiveSet&lt;int&gt;.Create();                          // hashed
        /// var ordered = ReactiveSet&lt;int&gt;.Create(preferSorting: true);   // sorted: int is comparable
        /// var points = ReactiveSet&lt;Point&gt;.Create(preferSorting: true);  // hashed when Point is not comparable
        /// </code>
        /// </example>
        public static ReactiveSet<T> Create(bool preferSorting=false) 
            => preferSorting && TypeHelpers.IsComparable(typeof(T)) 
                ? new ReactiveSortedSet<T>() 
                : new ReactiveHashedSet<T>();
    }
}