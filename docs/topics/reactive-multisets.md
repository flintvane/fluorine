[← Reactive sorted dictionaries](reactive-sorted-dictionaries.md) · [Topics](../index.md) · [Reactive arrays →](reactive-arrays.md)

# 16. Reactive multisets

`ReactiveMultiSet<TKey, TValue>` is a dictionary of sets. Each key holds a group of values. Use the multiset to add and remove pairs, and to look up a key or a pair. Use `Entries` for an immutable picture of the groups, keep that picture across reaction runs, and `Diff` it against a later picture.

```csharp
public ReactiveMultiSet<string, string> Tags = new ReactiveMultiSet<string, string>();
public IReactiveDictionaryVersion<string, IReactiveSetVersion<string>> TagEntries => Tags.Entries;
```

`Tags` is where you call `Add`, `Remove`, `Clear`, `Set`, `ContainsKey`, `TryGetValues` and `Contains`. `TagEntries` (or any other read of `Entries`) is the picture you enumerate or pass to `Diff`.

Creating one does not need a scheduler.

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

Inside a reaction, `TryGetValues` and `Contains` subscribe to that key's group. The reaction runs again when the key appears or disappears, and when the group under it changes. A different key does not rerun it.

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

`Count` is the number of pairs. `KeyCount` is the number of keys. Both record the same kind of whole-multiset read. So does enumerating the multiset (`foreach (var pair in tags)`), and so does `Keys`.

Outside a reaction, or inside `Reaction.Pause`, a read just reports the current picture and records no dependency ([Pausing](pausing.md)).

## Pictures: `Entries`

Each successful change publishes a new `Entries` picture: an `IReactiveDictionaryVersion<TKey, IReactiveSetVersion<TValue>>`. The public surface of that picture is `Count`, `ContainsKey`, `TryGetValue`, the indexer, `Keys`, `Values`, enumeration of each key with its group, and `Diff`.

Hold a previous picture in a variable that lives across runs:

```csharp
var tags = new ReactiveMultiSet<string, string>();
var applied = new List<string>();
IReactiveDictionaryVersion<string, IReactiveSetVersion<string>> seen = null;

reactor.Add(() =>
{
    var current = tags.Entries;
    foreach (var change in current.Diff(seen))
    {
        applied.Add(change.Kind + ":" + change.Key);
        if (change.Kind == ChangeKind.Updated)
        {
            foreach (var inner in change.Value.Diff(change.PreviousValue))
                applied.Add("  " + inner.Kind + ":" + inner.Item);
        }
    }
    seen = current;
});
```

`Diff` compares two pictures of the same multiset and returns the net `Added`, `Removed` and `Updated` keys as a `DictChange<TKey, IReactiveSetVersion<TValue>>[]`. `previous` is a picture of the same collection; a null `previous` counts as empty; a picture of another collection throws `ReactiveException`. It does not mark either picture as seen; storing `seen = current` is what remembers the picture you applied.

For an `Updated` key, `Value` is the new group and `PreviousValue` is the group you kept. `Value.Diff(PreviousValue)` is the change inside that group: the `Added`, `Removed` and `Updated` values.

When keys are sorted, `Entries` and `Diff` yield keys in comparer order. When values are sorted, each group enumerates and `Diff`s in comparer order.

Writes that happen before the reaction next runs are coalesced into one run ([When reactions run](when-reactions-run.md)). `Diff(seen)` then reports the net change since the last stored picture.

## Apply

`Apply` takes a sequence of those dictionary changes, such as a `Diff`, and runs them as a recipe on this multiset. `Added` adds the key and the values in its group, `Removed` removes the values in the given group, and `Updated` applies the `Diff` of the new group against `PreviousValue`. Each step uses this multiset's comparers, whatever multiset the changes came from. The `Removed` steps run first, then the `Added` steps, then the `Updated` steps. A `Removed` or `Updated` of an absent key, an `Added` of a present key, or a value step that does not fit the group, throws `ReactiveException` and leaves the multiset unchanged.

`Apply` publishes one new picture when the contents change, and returns true in that case. It records no read. A null sequence or a null key throws `ArgumentNullException`.

```csharp
var live = new ReactiveMultiSet<string, string>();
var mirror = new ReactiveMultiSet<string, string>(keysSorted: true, valuesSorted: true);
IReactiveDictionaryVersion<string, IReactiveSetVersion<string>> seen = live.Entries;

live.Add("maths", "Ada");
live.Add("maths", "Bea");
var current = live.Entries;
mirror.Apply(current.Diff(seen));
seen = current;
```

`Apply` can be called from any thread.

## Pictures as interfaces

`Entries` is an `IReactiveDictionaryVersion<TKey, IReactiveSetVersion<TValue>>`. Each group is an `IReactiveSetVersion<TValue>`. A method that takes those interfaces works with the pictures of any `ReactiveMultiSet<TKey, TValue>`, hashed or sorted:

```csharp
static void ReportNew(
    IReactiveDictionaryVersion<string, IReactiveSetVersion<string>> current,
    IReactiveDictionaryVersion<string, IReactiveSetVersion<string>> seen,
    List<string> applied)
{
    foreach (var change in current.Diff(seen))
        applied.Add(change.Kind + ":" + change.Key);
}
```

The `Diff` is between two pictures of the same multiset.

[← Reactive sorted dictionaries](reactive-sorted-dictionaries.md) · [Topics](../index.md) · [Reactive arrays →](reactive-arrays.md)
