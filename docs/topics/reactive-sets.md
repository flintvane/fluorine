[← The Reactive attribute and the source generator](reactive-attribute.md) · [Topics](../index.md) · [Reactive dictionaries →](reactive-dictionaries.md)

# 1. Reactive sets

`ReactiveSet<T>` is a mutable set that publishes immutable pictures of its members. Fluorine has two kinds: `ReactiveHashedSet<T>`, with no order, and `ReactiveSortedSet<T>`, in comparer order. Create a set with `ReactiveSet<T>.Create`. Use the set to add, remove and test membership. Use a `SetVersion<T>` to enumerate what is there now, keep that picture across reaction runs, and compare it with a later picture.

A common way to expose both is a field for the set and a property for the current picture:

```csharp
public ReactiveSet<string> Tags = ReactiveSet<string>.Create();
public SetVersion<string> TagValues => Tags.Values;
```

`Tags` is where you call `Add`, `Remove`, `Clear` and `Contains`. `TagValues` (or any other read of `Values`) is the picture you enumerate or pass to `Diff`.

`ReactiveSet<T>` derives from `Register`. Creating one does not need a scheduler.

## Creating a set

```csharp
var empty = ReactiveSet<int>.Create();
var names = ReactiveSet<string>.Create((IEqualityComparer<string>)StringComparer.OrdinalIgnoreCase);
var ordered = ReactiveSet<int>.Create(preferSorting: true);
var ranked = ReactiveSet<string>.Create((IComparer<string>)StringComparer.OrdinalIgnoreCase);
names.Set(new[] { "Ada", "Byron" });
```

- `Create()` starts empty as a hashed set, with `EqualityComparer<T>.Default`.
- `Create(IEqualityComparer<T>)` starts empty as a hashed set with that comparer.
- `Create(IComparer<T>)` starts empty as a sorted set with that comparer.
- `Create(preferSorting: true)` starts empty as a sorted set when `T` is comparable, with `Comparer<T>.Default`.
- `Create(preferSorting: true)` returns a `ReactiveSortedSet<T>` when `T` is comparable, and a `ReactiveHashedSet<T>` otherwise.
- Membership on a hashed set uses that comparer's `Equals` and `GetHashCode`. Hash codes must stay stable while an element is in the set.
- A null element is a valid member when `T` can be null.

`Add` returns `false` for an item that is already present; `Remove` returns `false` for an item that is not.

```csharp
names.Add("Ada");          // returns true
names.Add("ada");          // returns false: already present under OrdinalIgnoreCase
names.Contains("ADA");     // true
names.Remove("aDa");       // returns true
names.Clear();             // drops every member; a second Clear does nothing
```

`Add`, `Remove` and `Clear` can be called from any thread. An add or remove that does not change membership triggers nothing.

`Set` makes the contents equal to the given elements, keeping the stored instance of an element already present. It publishes one new picture when the contents change, and returns true in that case. It records no read, so the call does not subscribe the running reaction to the set. Whole-set readers run once; a `Contains` reaction runs only for an element that was added or removed. A null sequence throws `ArgumentNullException`.

```csharp
tags.Set(new[] { "maths", "physics" });
```

`Set` can be called from any thread.

## Two kinds of dependency

### One element: `Contains`

```csharp
reactor.Add(() =>
{
    badge.Visible = tags.Contains("urgent");
});
```

Inside a reaction, `Contains` subscribes only to that element's presence. The reaction runs again when that element is added or removed (including when `Clear` removes it). Adding or removing a different element does not rerun it.

Outside a reaction, or inside `Reaction.Pause`, `Contains` just reports the current picture and records no dependency ([Pausing](pausing.md)).

### The whole set: `Values`, `Count` and enumeration

```csharp
reactor.Add(() =>
{
    countLabel.Text = tags.Values.Count.ToString();
});
```

`Values` records a read on the set itself, then returns the current `SetVersion<T>`. The reaction runs again after any membership change: an `Add` or `Remove` that returns `true`, a `Clear` that had something to drop, or an `Apply` that returns true.

`Count` records the same kind of read. So does enumerating the set (`foreach (var tag in tags)`), because that enumerator is `Values`'s enumerator.

The picture itself is a snapshot. `version.Contains`, `version.Count` and `foreach` over a picture you already hold do not subscribe further.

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
var numbers = ReactiveSet<int>.Create();
var applied = new List<string>();
SetVersion<int> seen = null;

reactor.Add(() =>
{
    var current = numbers.Values;
    foreach (var change in current.Diff(seen))
        applied.Add(change.Kind + ":" + change.Item);
    seen = current;
});
```

`Diff` compares two pictures and returns the net `Added`, `Removed` and `Updated` items as a `SetChange<T>[]`. It does not mark either picture as seen; storing `seen = current` is what remembers the picture you applied. `previous` is a picture of the same collection; a null `previous` counts as empty; a picture of another collection throws `ReactiveException`.

Writes that happen before the reaction next runs are coalesced into one run ([When reactions run](when-reactions-run.md)). `Diff(seen)` then reports the net change since the last stored picture: adding `1` and `2` and then removing `1` appears as `Added: 2`.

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

When the two pictures come from the same set, they share the branches that did not change. `Diff` returns immediately when the structure is identical, and otherwise walks only the branches that differ.

## Apply

`Apply` takes a sequence of `SetChange<T>` values, such as a `Diff`, and runs them as a recipe on this set. `Added` runs `Add`, `Removed` runs `Remove`, and `Updated` stores the given `Item` in place of the stored instance. Each step uses this set's comparer, whatever set the changes came from. The `Removed` steps run first, then the `Added` steps, then the `Updated` steps. A `Removed` or `Updated` of an absent element, or an `Added` of a present element, throws `ReactiveException` and leaves the set unchanged.

`Apply` publishes one new picture when the contents change, and returns true in that case. It records no read. Whole-set readers run once; a `Contains` reaction runs only for an element that was added or removed. A null sequence throws `ArgumentNullException`.

```csharp
var live = ReactiveSet<string>.Create();
var mirror = ReactiveSet<string>.Create((IComparer<string>)StringComparer.OrdinalIgnoreCase);
SetVersion<string> seen = live.Values;

live.Add("Ada");
live.Add("Byron");
var current = live.Values;
mirror.Apply(current.Diff(seen));
seen = current;
```

`Apply` can be called from any thread.

## `ReactiveSet<T>`

`ReactiveSet<T>` is the shared surface for a hashed set and a sorted set. A method that takes that type works with either kind: it can call `Add`, `Remove`, `Clear`, `Set`, `Apply` and `Contains`, read `Count`, and read `Values`.

`Values` returns a `SetVersion<T>`, the current picture. You can enumerate it, ask `Count` and `Contains`, and `Diff` it against an earlier picture. `previous` is a picture of the same collection; a null `previous` counts as empty; a picture of another collection throws `ReactiveException`.

```csharp
static void ReportNew(
    ReactiveSet<string> tags,
    IEnumerable<string> incoming,
    List<string> applied)
{
    SetVersion<string> seen = tags.Values;
    tags.Set(incoming);
    foreach (var change in tags.Values.Diff(seen))
        applied.Add(change.Kind + ":" + change.Item);
}
```

`ReactiveSet<string>.Create()` and `ReactiveSet<string>.Create(preferSorting: true)` are both valid arguments. The `Diff` is between two pictures of the set that was passed in.

To show a set in a WPF `ItemsControl` or `ListBox`, use `ObservableCollectionConverter` ([Showing a reactive set in WPF](observable-collections.md)).

---

*Membership reads follow register recording (§7.1, cs 12.8–12.11); writing, including `Set`, follows cs 12.4; `Apply` follows cs 12.16; versions and `Diff` follow cs 12.12–12.15; `ReactiveSet<T>` follows cs 12.1; `Create` follows cs 12.23; queued runs coalesce as usual (§4.4). (§ = spec/semantics.md 0.10, cs = spec/semantics-cs.md 0.6)*

[← The Reactive attribute and the source generator](reactive-attribute.md) · [Topics](../index.md) · [Reactive dictionaries →](reactive-dictionaries.md)
