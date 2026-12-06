[← Reactive dictionaries](reactive-dictionaries.md) · [Topics](../index.md) · [Reactive sorted dictionaries →](reactive-sorted-dictionaries.md)

# 14. Reactive sorted sets

`ReactiveSortedSet<T>` is the ordered kind of [`ReactiveSet<T>`](reactive-sets.md): a mutable set that publishes immutable pictures of its members, kept in comparer order. Create one with `ReactiveSet<T>.Create(IComparer<T>)`, or with `Create(preferSorting: true)` when `T` is comparable. Use the set to add, remove and test membership. Use a `SetVersion<T>` to enumerate what is there now, keep that picture across reaction runs, and compare it with a later picture.

It follows the same rules as a [reactive set](reactive-sets.md). The difference is the order. Membership uses `IComparer<T>` instead of an equality comparer, and enumeration and `Diff` both run in that order. A picture shares unchanged structure with the picture it was built from.

A common way to expose both is a field for the set and a property for the current picture:

```csharp
public ReactiveSet<string> Names = ReactiveSet<string>.Create(preferSorting: true);
public SetVersion<string> NameValues => Names.Values;
```

`Names` is where you call `Add`, `Remove`, `Clear` and `Contains`. `NameValues` (or any other read of `Values`) is the picture you enumerate or pass to `Diff`.

`ReactiveSortedSet<T>` derives from `ReactiveSet<T>`. Creating one does not need a scheduler. A method that takes `ReactiveSet<T>` works with this set or a hashed set ([`ReactiveSet<T>`](reactive-sets.md#reactivesett)).

## Creating a set

```csharp
var empty = ReactiveSet<int>.Create(preferSorting: true);
var names = ReactiveSet<string>.Create((IComparer<string>)StringComparer.OrdinalIgnoreCase);
names.Set(new[] { "Ada", "Byron" });
```

- `Create(IComparer<T>)` starts empty as a sorted set with that comparer. Use it to order by a key.
- `Create(preferSorting: true)` starts empty as a sorted set when `T` is comparable, with `Comparer<T>.Default`.
- `Create(preferSorting: true)` returns a `ReactiveSortedSet<T>` when `T` is comparable, and a `ReactiveHashedSet<T>` otherwise.
- To order items by a key, pass a comparer on the key, for example `Comparer<Item>.Create((a, b) => a.Id.CompareTo(b.Id))`. The item type does not have to implement `IComparable`; that fits types with a natural order, together with `preferSorting: true`. Items the comparer reports as equal are one element, so compare something unique, such as an id, when two items can share the sort key.
- Membership uses that comparer. Compare returning zero means the same element. A comparison result must stay stable while the element is in the set.
- A null element is a valid member when `T` can be null and the comparer accepts it. `Comparer<string>.Default` sorts null before every string.

`Add` returns `false` for an item the comparer already considers present; `Remove` returns `false` for an item that is not. An add that finds a match leaves the stored instance in place.

```csharp
names.Add("Ada");          // returns true
names.Add("ada");          // returns false: already present under OrdinalIgnoreCase
names.Contains("ADA");     // true
names.Remove("aDa");       // returns true
names.Clear();             // drops every member; a second Clear does nothing
```

`Add`, `Remove` and `Clear` can be called from any thread. An add or remove that does not change membership triggers nothing.

`Set` is the same operation as on a `ReactiveSet<T>`: it makes the contents equal to the given elements, keeps stored instances, and records no read ([Reactive sets](reactive-sets.md)).

`Apply` is the same operation as on a `ReactiveSet<T>`: it runs a sequence of changes, such as a `Diff`, as a recipe, and each step uses this set's comparer. A step that does not fit the target throws `ReactiveException` and leaves the set unchanged ([Apply](reactive-sets.md#apply)).

Enumerating the set yields members from low to high under the comparer. With `Comparer<int>.Default`, `1` comes before `2`. With `StringComparer.OrdinalIgnoreCase`, `"Ada"` comes before `"Byron"`.

## Two kinds of dependency

### One element: `Contains`

```csharp
reactor.Add(() =>
{
    badge.Visible = names.Contains("Ada");
});
```

Inside a reaction, `Contains` subscribes only to that element's presence. The reaction runs again when that element is added or removed (including when `Clear` removes it). Adding or removing a different element does not rerun it. The element is matched with the comparer, so a watch on `"Ada"` also sees `"ada"` when the comparer is `OrdinalIgnoreCase`.

Outside a reaction, or inside `Reaction.Pause`, `Contains` just reports the current picture and records no dependency ([Pausing](pausing.md)).

### The whole set: `Values`, `Count` and enumeration

```csharp
reactor.Add(() =>
{
    countLabel.Text = names.Values.Count.ToString();
});
```

`Values` records a read on the set itself, then returns the current `SetVersion<T>`. The reaction runs again after any membership change: an `Add` or `Remove` that returns `true`, a `Clear` that had something to drop, or an `Apply` that returns true.

`Count` records the same kind of read. So does enumerating the set (`foreach (var name in names)`), because that enumerator is `Values`'s enumerator.

The picture itself is a snapshot. `version.Contains`, `version.Count` and `foreach` over a picture you already hold do not subscribe further. A held picture stays as it was when later writes publish a new one.

## Pictures: `SetVersion<T>`

Each successful change publishes a new `SetVersion<T>`. Unchanged structure is shared with the picture it was built from. A version does not point back at the older one, so a picture nobody holds can be collected. The public surface of a picture is:

```csharp
public abstract class SetVersion<T> : IReadOnlyCollection<T>
{
    public int Count { get; }
    public bool Contains(T item);
    public SetChange<T>[] Diff(SetVersion<T> previous);
}
```

Hold a previous picture in a variable that lives across runs:

```csharp
var names = ReactiveSet<string>.Create(preferSorting: true);
var applied = new List<string>();
SetVersion<string> seen = null;

reactor.Add(() =>
{
    var current = names.Values;
    foreach (var change in current.Diff(seen))
        applied.Add(change.Kind + ":" + change.Item);
    seen = current;
});
```

`Diff` compares two pictures and returns the net `Added`, `Removed` and `Updated` items as a `SetChange<T>[]`, in comparer order. It does not mark either picture as seen; storing `seen = current` is what remembers the picture you applied. `previous` is a picture of the same collection; a null `previous` counts as empty, so `Diff(null)` lists every current member as `Added`, still in order; a picture of another collection throws `ReactiveException`.

Writes that happen before the reaction next runs are coalesced into one run ([When reactions run](when-reactions-run.md)). `Diff(seen)` then reports the net change since the last stored picture: adding `"Ada"` and `"Byron"` and then removing `"Ada"` appears as `Added: Byron`.

If a run returns before it updates `seen`, the next run still diffs against that older picture and applies everything that has happened since.

```csharp
public enum ChangeKind { Added, Removed, Updated }

public readonly struct SetChange<T>
{
    public ChangeKind Kind { get; }
    public T Item { get; }
    public T Previous { get; }
}
```

`ChangeKind` and `SetChange<T>` are shared by both kinds of set. `Item` is the added instance, the removed instance, or the instance now stored for `Updated`. `Previous` is the instance that was stored for `Updated`, and `default(T)` for `Added` and `Removed`. `Updated` is reported when both pictures hold an equal element as different instances of a reference type: `Item` is the instance in the newer picture, `Previous` the one in the picture you kept.

---

*Membership reads follow register recording (§7.1, cs 12.8–12.11); writing, including `Set`, follows cs 12.4; `Apply` follows cs 12.16; versions and `Diff` follow cs 12.12–12.15 and cs 12.24–12.27; `ReactiveSet<T>` follows cs 12.1; `Create` follows cs 12.23. (§ = spec/semantics.md 0.10, cs = spec/semantics-cs.md 0.6)*

[← Reactive dictionaries](reactive-dictionaries.md) · [Topics](../index.md) · [Reactive sorted dictionaries →](reactive-sorted-dictionaries.md)
