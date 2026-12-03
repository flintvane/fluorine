[← Reactive sorted dictionaries](reactive-sorted-dictionaries.md) · [Topics](../index.md) · [Reactive arrays →](reactive-arrays.md)

# 16. Reactive multisets

`ReactiveMultiSet<TKey, TValue>` holds a set of values for each key. Each key holds a group of values, and each key with one of its values is a pair. Use the multiset to add and remove pairs, and to look up a key or a pair. Use `Entries` for an immutable picture of the pairs, keep that picture across reaction runs, and `Diff` it against a later picture.

```csharp
public ReactiveMultiSet<string, string> Tags = new ReactiveMultiSet<string, string>();
public IReactiveMultiSetVersion<string, string> TagEntries => Tags.Entries;
```

`Tags` is where you call `Add`, `Remove`, `Clear`, `Set`, `ContainsKey`, `TryGetValues` and `Contains`. `TagEntries` (or any other read of `Entries`) is the picture you enumerate or pass to `Diff`.

Creating one does not need a scheduler.

Like the other collections, the multiset is a register. It has a settable `Name` for logs and debugging, and a whole-multiset read is a read on the multiset itself.

## Creating a multiset

```csharp
var tags = new ReactiveMultiSet<string, string>();
var names = new ReactiveMultiSet<string, int>(
    keyEquality: StringComparer.OrdinalIgnoreCase);
var ordered = new ReactiveMultiSet<string, string>(
    keysSorted: true,
    valuesSorted: true);
var ranked = new ReactiveMultiSet<string, string>(
    new[] { new KeyValuePair<string, string>("maths", "Ada") },
    keysSorted: true,
    valuesSorted: true,
    keyOrder: StringComparer.OrdinalIgnoreCase,
    valueOrder: StringComparer.Ordinal);
```

- `new ReactiveMultiSet<TKey, TValue>()` starts empty. Keys and values are hashed, with `EqualityComparer<TKey>.Default` and `EqualityComparer<TValue>.Default`.
- `keysSorted: true` keeps keys in comparer order, with `Comparer<TKey>.Default` unless you pass `keyOrder`. `valuesSorted: true` does the same for the values in each group.
- The constructor that takes `IEnumerable<KeyValuePair<TKey, TValue>>` stores those pairs. A null sequence throws `ArgumentNullException`.
- `KeysSorted` and `ValuesSorted` report the choice you made.
- A hash side uses its `IEqualityComparer`. A sorted side uses its `IComparer`, and a comparison of zero is the same element. A hash code or comparison result must stay stable while that key or value is present.
- A null key is rejected. A null value is a valid member when `TValue` can be null and the value comparer accepts it.

## Writes

```csharp
tags.Add("maths", "Ada");     // returns true
tags.Add("maths", "Bea");     // returns true
tags.Add("maths", "Ada");     // returns false: already present under that key
tags.Remove("maths", "Bea");  // returns true; the key remains
tags.Remove("maths");         // drops the key and every value under it
tags.Clear();
```

`Add` returns false when that value is already present under the key, and leaves the stored instance in place. `Remove(key, value)` returns false when that pair is absent. `Remove(key)` returns false when the key is absent. When the last value under a key is removed, the key leaves with it.

`Add`, `Remove` and `Clear` can be called from any thread. A write that leaves the contents unchanged triggers nothing.

`Set` makes the pairs equal to the given sequence, keeping the stored instance of a value already present under its key. It publishes one new picture when the contents change, and returns true in that case. It records no read. A null sequence throws `ArgumentNullException`.

```csharp
tags.Set(new[]
{
    new KeyValuePair<string, string>("maths", "Ada"),
    new KeyValuePair<string, string>("maths", "Bea")
});
```

`Set` can be called from any thread.

## Three kinds of dependency

### One key's presence: `ContainsKey`

```csharp
reactor.Add(() =>
{
    badge.Visible = tags.ContainsKey("maths");
});
```

Inside a reaction, `ContainsKey` subscribes only to that key's presence. The reaction runs again when that key is added or removed (including when the last value under it leaves, or when `Clear` removes it). Adding or removing a value under a key that stays present does not rerun it. A different key does not rerun it.

### One key's group: `TryGetValues` and `Contains`

```csharp
reactor.Add(() =>
{
    if (tags.TryGetValues("maths", out var group))
        countLabel.Text = group.Count.ToString();
});
```

```csharp
reactor.Add(() =>
{
    marked = tags.Contains("maths", "Ada");
});
```

Inside a reaction, `TryGetValues` and `Contains` subscribe to that key's whole group. The reaction runs again when the key appears or disappears, and when any value under it changes, also a value other than the one `Contains` asked about. A different key does not rerun it.

`TryGetValues` returns the current picture of the group, an `IReactiveSetVersion<TValue>`. Reads on a picture you already hold do not subscribe further.

### The whole multiset: `Entries`, `Count`, `KeyCount` and enumeration

```csharp
reactor.Add(() =>
{
    pairLabel.Text = tags.Count.ToString();
    keyLabel.Text = tags.KeyCount.ToString();
});
```

`Entries` records a read on the multiset itself, then returns the current picture. The reaction runs again after any real change: an `Add` or `Remove` that returns true, a `Set` that returns true, a `Clear` that had something to drop, or an `Apply` that returns true.

`Count` is the number of pairs. `KeyCount` is the number of keys. The picture has the same two counts. Both record the same kind of whole-multiset read. So does enumerating the multiset (`foreach (var pair in tags)`), and so does `Keys`.

Outside a reaction, or inside `Reaction.Pause`, a read just reports the current picture and records no dependency ([Pausing](pausing.md)).

## Pictures: `Entries`

Each successful change publishes a new `Entries` picture: an `IReactiveMultiSetVersion<TKey, TValue>`. The picture offers `Count` (pairs), `KeyCount`, `Keys`, `ContainsKey`, `Contains(key, value)`, `TryGetValues`, enumeration of its pairs, and `Diff`. `TryGetValues` on a picture gives the group of that key as an `IReactiveSetVersion<TValue>`. Reads on a picture record nothing.

Hold a previous picture in a variable that lives across runs:

```csharp
var tags = new ReactiveMultiSet<string, string>();
var applied = new List<string>();
IReactiveMultiSetVersion<string, string> seen = null;

reactor.Add(() =>
{
    var current = tags.Entries;
    foreach (var change in current.Diff(seen))
        applied.Add(change.Kind + ":" + change.Key + ":" + change.Value);
    seen = current;
});
```

`Diff` compares two pictures of the same multiset and returns the net pairs that were `Added` or `Removed`, as a `MultiSetChange<TKey, TValue>[]`. Each change has `Kind`, `Key` and `Value`. A pair that was removed and added again between the two pictures is no change. When a value is replaced by an equal value that is another instance, `Diff` reports the old instance as `Removed` and the new one as `Added`. A null `previous` counts as empty; a picture of another multiset throws `ReactiveException`. `Diff` does not mark either picture as seen; storing `seen = current` is what remembers the picture you applied.

When keys are sorted, `Keys`, enumeration and `Diff` yield keys in comparer order. When values are sorted, the values of each key come in comparer order.

Writes that happen before the reaction next runs are coalesced into one run ([When reactions run](when-reactions-run.md)). `Diff(seen)` then reports the net change since the last stored picture.

## Apply

`Apply` takes a sequence of `MultiSetChange<TKey, TValue>`, such as a `Diff`, and runs it as a recipe on this multiset: `Added` adds the pair and `Removed` removes it. Each step uses this multiset's comparers, whatever multiset the changes came from. The `Removed` steps run first, then the `Added` steps. A `Removed` of an absent pair, an `Added` of a present pair, or a change of kind `Updated`, throws `ReactiveException` and leaves the multiset unchanged. A key leaves with its last value.

`Apply` publishes one new picture when the contents change, and returns true in that case; a recipe with no net change returns false. It records no read. A null sequence or a null key throws `ArgumentNullException`.

```csharp
var live = new ReactiveMultiSet<string, string>();
var mirror = new ReactiveMultiSet<string, string>(keysSorted: true, valuesSorted: true);
IReactiveMultiSetVersion<string, string> seen = live.Entries;

live.Add("maths", "Ada");
live.Add("maths", "Bea");
var current = live.Entries;
mirror.Apply(current.Diff(seen));
seen = current;

mirror.Apply(new[]
{
    new MultiSetChange<string, string>(ChangeKind.Removed, "maths", "Bea"),
    new MultiSetChange<string, string>(ChangeKind.Added, "physics", "Bea")
});
```

`Apply` can be called from any thread.

## Pictures as interfaces

`Entries` is an `IReactiveMultiSetVersion<TKey, TValue>`. A method that takes that interface works with the pictures of any `ReactiveMultiSet<TKey, TValue>`, hashed or sorted:

```csharp
static void ReportNew(
    IReactiveMultiSetVersion<string, string> current,
    IReactiveMultiSetVersion<string, string> seen,
    List<string> applied)
{
    foreach (var change in current.Diff(seen))
        applied.Add(change.Kind + ":" + change.Key + ":" + change.Value);
}
```

The `Diff` is between two pictures of the same multiset.


---

*The multiset derives from `Register` and has its `Name` (cs 12.1, 1.9). A pair is present or absent, and a key leaves with its last value (cs 12.38). Matching of keys and of values follows cs 12.39. `ContainsKey` follows cs 12.44 and 12.8; `TryGetValues` and `Contains` record a read on the key's whole group (cs 12.44). Whole-multiset reads and `Entries` follow cs 12.44 and 12.10; writing, including `Set` and `Apply`, follows cs 12.43; pictures and `Diff` follow cs 12.41–12.42 and 12.45. Queued runs coalesce as usual (§4.4). (§ = spec/semantics.md 0.10, cs = spec/semantics-cs.md 0.6)*

[← Reactive sorted dictionaries](reactive-sorted-dictionaries.md) · [Topics](../index.md) · [Reactive arrays →](reactive-arrays.md)
