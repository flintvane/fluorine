[← Reactive sorted dictionaries](reactive-sorted-dictionaries.md) · [Topics](../index.md) · [Reactive arrays →](reactive-arrays.md)

# 16. Reactive multi-dictionaries

`ReactiveMultiDictionary<TKey, TValue>` keeps a set of values for each key. A key with one of its values is a pair; a pair is present or absent. A key is present while at least one value is stored under it, and leaves with its last value. Use the multi-dictionary to add and remove pairs, and to look up a key or a pair. Use `Entries` for an immutable picture of the pairs, keep that picture across reaction runs, and `Diff` it against a later picture.

```csharp
public ReactiveMultiDictionary<string, string> Tags = ReactiveMultiDictionary<string, string>.Create();
public MultiDictVersion<string, string> TagEntries => Tags.Entries;
```

`Tags` is where you call `Add`, `Remove`, `Clear`, `Set`, `ContainsKey`, `TryGetValues` and `Contains`. `TagEntries` (or any other read of `Entries`) is the picture you enumerate or pass to `Diff`.

Reading and writing can be done from any thread, and creating one does not need a scheduler.

Like the other collections, the multi-dictionary is a register. It has a settable `Name` for logs and debugging, and a read of the whole multi-dictionary is a read on the multi-dictionary itself.

## Creating a multi-dictionary

```csharp
var tags = ReactiveMultiDictionary<string, string>.Create();
var names = ReactiveMultiDictionary<string, int>.Create(
    (IEqualityComparer<string>)StringComparer.OrdinalIgnoreCase,
    EqualityComparer<int>.Default);
var ordered = ReactiveMultiDictionary<string, string>.Create(preferSortedKeys: true, preferSortedValues: true);
var ranked = ReactiveMultiDictionary<string, string>.Create(
    (IComparer<string>)StringComparer.OrdinalIgnoreCase,
    (IComparer<string>)StringComparer.Ordinal);
```

- `Create()` makes both sides unordered.
- `Create(IEqualityComparer<TKey>, IEqualityComparer<TValue>)` makes both sides unordered, with those comparers.
- `Create(IEqualityComparer<TKey>, IComparer<TValue>)` makes the keys unordered and the values ordered.
- `Create(IComparer<TKey>, IEqualityComparer<TValue>)` makes the keys ordered and the values unordered.
- `Create(IComparer<TKey>, IComparer<TValue>)` makes both sides ordered.
- `Create(bool preferSortedKeys = false, bool preferSortedValues = false)` makes a side ordered when that preference is true and the type of that side is comparable, and unordered otherwise. `preferSortedKeys` and `preferSortedValues` are preferences.
- `KeysSorted` is true when the keys are ordered, and `ValuesSorted` when the values are: they report the kind that was actually created.
- An unordered side is matched with an `IEqualityComparer`. An ordered side is matched and enumerated with an `IComparer`. A hash code or a comparison result must stay stable while that key or value is present.
- A null key throws `ArgumentNullException`, on the multi-dictionary and in `Set` and `Apply`. A value may be null when the comparer of its side accepts it.

## Writes

```csharp
tags.Add("maths", "Ada");     // returns true
tags.Add("maths", "Bea");     // returns true
tags.Add("maths", "Ada");     // returns false: already present under that key
tags.Remove("maths", "Bea");  // returns true; the key remains
tags.Remove("maths");         // drops the key and every value under it
tags.Clear();
```

`Add` returns false when the pair is present, and leaves the stored instance in place. `Remove(key, value)` returns false when the pair is absent. `Remove(key)` removes the key with all its values and returns false when the key is absent. `Clear` removes everything. A key leaves with its last value.

`Add`, `Remove` and `Clear` can be called from any thread. A write that leaves the contents unchanged triggers nothing.

`Set` makes the pairs equal to the given pairs, keeping the stored instance of every pair already present. A write that changes the contents publishes one picture and returns true; one that changes nothing publishes nothing, triggers nothing and returns false. Writes record no read. A null sequence throws `ArgumentNullException`.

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

`TryGetValues` returns the current picture of the group, a `SetVersion<TValue>`. Reads on a picture you already hold do not subscribe further.

### The whole multi-dictionary: `Entries`, `Count`, `KeyCount` and enumeration

```csharp
reactor.Add(() =>
{
    pairLabel.Text = tags.Count.ToString();
    keyLabel.Text = tags.KeyCount.ToString();
});
```

`Entries` records a read on the multi-dictionary itself, then returns the current picture. The reaction runs again after any real change: an `Add` or `Remove` that returns true, a `Set` that returns true, a `Clear` that had something to drop, or an `Apply` that returns true.

`Count` is the number of pairs. `KeyCount` is the number of keys. The picture has the same two counts. Both record the same kind of read of the whole multi-dictionary. So does enumerating the multi-dictionary (`foreach (var pair in tags)`), and so does `Keys`.

Outside a reaction, or inside `Reaction.Pause`, a read just reports the current picture and records no dependency ([Pausing](pausing.md)).

## Pictures: `MultiDictVersion<TKey, TValue>`

Each successful change publishes a new `Entries` picture: a `MultiDictVersion<TKey, TValue>`. `Entries` returns the same picture object until the contents change. The picture offers `Count`, the number of pairs, `KeyCount`, `Keys`, `ContainsKey`, `Contains(key, value)`, `TryGetValues`, which gives the values of a key as a `SetVersion<TValue>`, enumeration of the pairs, and `Diff`. Reads on a picture record nothing, and a picture keeps no older picture alive.

Hold a previous picture in a variable that lives across runs:

```csharp
var tags = ReactiveMultiDictionary<string, string>.Create();
var applied = new List<string>();
MultiDictVersion<string, string> seen = null;

reactor.Add(() =>
{
    var current = tags.Entries;
    foreach (var change in current.Diff(seen))
        applied.Add(change.Kind + ":" + change.Key + ":" + change.Value);
    seen = current;
});
```

`Diff` returns the net pair changes from `previous` to this picture as a `MultiDictChange<TKey, TValue>[]`. Each change has `Kind`, `Key` and `Value`. `Kind` is `Added` or `Removed`. A pair present in both pictures is no change. When a key holds an equal value as a different instance of a reference type, the old instance is `Removed` and the new one `Added`. `previous` must be a picture of the same multi-dictionary; a picture of another multi-dictionary throws `ReactiveException`. A null `previous` counts as empty. `Diff` changes neither picture; storing `seen = current` is what remembers the picture you applied.

Enumeration of the multi-dictionary and of a picture yields the pairs key by key. When the keys are ordered, they come in key order; when the values are ordered, the values of a key come in value order; `Diff` follows the same order.

Writes that happen before the reaction next runs are coalesced into one run ([When reactions run](when-reactions-run.md)). `Diff(seen)` then reports the net change since the last stored picture.

## Apply

`Apply` takes a sequence of `MultiDictChange<TKey, TValue>`, such as a `Diff`, and runs it as a recipe with the comparers of this multi-dictionary: `Added` adds the pair and `Removed` removes it. The `Removed` steps run first, then the `Added` steps, each on the contents left by the steps before it. A `Removed` of an absent pair, an `Added` of a present pair, or a change of kind `Updated`, throws `ReactiveException` and leaves the multi-dictionary unchanged. A key leaves with its last value.

A write that changes the contents publishes one picture and returns true; one that changes nothing publishes nothing, triggers nothing and returns false. `Apply` records no read. `Set` and `Apply` trigger whole-collection reads once, presence reads for keys added or removed, and group reads for keys whose values changed. A null sequence or a null key throws `ArgumentNullException`.

```csharp
var live = ReactiveMultiDictionary<string, string>.Create();
var mirror = ReactiveMultiDictionary<string, string>.Create(preferSortedKeys: true, preferSortedValues: true);
MultiDictVersion<string, string> seen = live.Entries;

live.Add("maths", "Ada");
live.Add("maths", "Bea");
var current = live.Entries;
mirror.Apply(current.Diff(seen));
seen = current;

mirror.Apply(new[]
{
    new MultiDictChange<string, string>(ChangeKind.Removed, "maths", "Bea"),
    new MultiDictChange<string, string>(ChangeKind.Added, "physics", "Bea")
});
```

`Apply` can be called from any thread.

## `MultiDictVersion<TKey, TValue>`

`Entries` is a `MultiDictVersion<TKey, TValue>`. A method that takes that type works with the pictures of any `ReactiveMultiDictionary<TKey, TValue>`:

```csharp
static void ReportNew(
    MultiDictVersion<string, string> current,
    MultiDictVersion<string, string> seen,
    List<string> applied)
{
    foreach (var change in current.Diff(seen))
        applied.Add(change.Kind + ":" + change.Key + ":" + change.Value);
}
```

The `Diff` is between two pictures of the same multi-dictionary.

---

*The multi-dictionary derives from `Register` and has its `Name` (cs 12.1, 1.9). A pair is present or absent, and a key leaves with its last value (cs 12.38). `Create`, `KeysSorted` and `ValuesSorted` follow cs 12.39. A null key throws `ArgumentNullException` (cs 12.40). `ContainsKey` follows cs 12.44 and 12.8; `TryGetValues` and `Contains` record a read on the key's whole group (cs 12.44). Whole-collection reads and `Entries` follow cs 12.44 and 12.10; writing, including `Set` and `Apply`, follows cs 12.43; pictures and `Diff` follow cs 12.41–12.42 and 12.45. Queued runs coalesce as usual (§4.4). (§ = spec/semantics.md 0.10, cs = spec/semantics-cs.md 0.6)*

[← Reactive sorted dictionaries](reactive-sorted-dictionaries.md) · [Topics](../index.md) · [Reactive arrays →](reactive-arrays.md)
