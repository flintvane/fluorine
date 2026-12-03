[← Reactive sorted sets](reactive-sorted-sets.md) · [Topics](../index.md) · [Reactive multisets →](reactive-multisets.md)

# 15. Reactive sorted dictionaries

`ReactiveSortedDictionary<TKey, TValue>` is a mutable dictionary that publishes immutable pictures of its entries, kept in key order. Use the dictionary to add, replace, remove and look up keys. Use a `Version` to enumerate what is there now, keep that picture across reaction runs, and compare it with a later picture.

It follows the same rules as a [reactive dictionary](reactive-dictionaries.md). The difference is the order. Keys use `IComparer<TKey>` instead of an equality comparer, and enumeration and `Diff` both run in that order. A picture shares unchanged structure with the picture it was built from.

A common way to expose both is a field for the dictionary and a property for the current picture:

```csharp
public ReactiveSortedDictionary<string, int> Scores = new ReactiveSortedDictionary<string, int>();
public ReactiveSortedDictionary<string, int>.Version ScoreEntries => Scores.Entries;
```

`Scores` is where you call `Add`, `SetValue`, `Remove`, `Clear`, `ContainsKey` and `TryGetValue`. `ScoreEntries` (or any other read of `Entries`) is the picture you enumerate or pass to `Diff`.

`ReactiveSortedDictionary<TKey, TValue>` derives from `Register` and implements `IReactiveDictionary<TKey, TValue>`. Creating one does not need a scheduler. A method that takes that interface works with this dictionary or a `ReactiveDictionary<TKey, TValue>` ([`IReactiveDictionary<TKey, TValue>`](reactive-dictionaries.md#ireactivedictionarytkey-tvalue)).

## Creating a dictionary

```csharp
var empty = new ReactiveSortedDictionary<string, int>();
var seeds = new ReactiveSortedDictionary<string, int>(new[]
{
    new KeyValuePair<string, int>("b", 3),
    new KeyValuePair<string, int>("a", 1)
});
var names = new ReactiveSortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
var mixed = new ReactiveSortedDictionary<string, int>(
    new[] { new KeyValuePair<string, int>("Ada", 1) }, StringComparer.OrdinalIgnoreCase);
```

- `new ReactiveSortedDictionary<TKey, TValue>()` starts empty and uses `Comparer<TKey>.Default`.
- The constructor that takes pairs stores those entries. A null sequence throws `ArgumentNullException`. A null key throws `ArgumentNullException`.
- `Comparer` returns the comparer the dictionary was created with. A null comparer means the default.
- Keys use that comparer. Compare returning zero means the same key. A comparison result must stay stable while the key is present.
- Values use `object.Equals`, the same comparison a register uses ([Equality](equality.md)). Implementing `IEquatable<TValue>` alone does not count. An equal value is left as it was: the stored instance stays, and nothing is published.
- A null key is rejected. A null value is a valid entry when `TValue` can be null.

The constructors store the entries without triggering reactions.

```csharp
names.Add("Ada", 1);                    // returns true
names.Add("ada", 2);                    // returns false: "Ada" is already present, and its value stays 1
names.ContainsKey("ADA");               // true
names.SetValue("ada", 1);               // returns false: the value compares equal
names.SetValue("ada", 4, out var old);  // returns true, old is 1
names.Remove("aDa");                    // returns true
names.Clear();                          // drops every entry; a second Clear does nothing
```

`Add` returns false when the key is already present and leaves the stored value alone. `Remove` returns false when the key is absent. `SetValue` returns true when the picture changes: the key was absent, or it was present and `object.Equals` says the value differs. The overload with `out oldValue` sets `oldValue` to the value that was stored, or to `default(TValue)` when the key was absent. `default(TValue)` is also a legal stored value, so that pair of results does not by itself say the key was new.

The indexer follows the usual dictionary shape. The setter adds or replaces. The getter throws `KeyNotFoundException` when the key is absent.

```csharp
names["Ada"] = 1;
var score = names["Ada"];
```

`Add`, `SetValue`, the indexer setter, `Remove` and `Clear` can be called from any thread. A write that leaves the picture unchanged triggers nothing. Replacing a value keeps the key instance that was already stored.

`Apply` is the same operation as on a `ReactiveDictionary<TKey, TValue>`: it runs a sequence of changes, such as a `Diff`, as a recipe, and each step uses this dictionary's key comparer. A step that does not fit the target throws `ReactiveException` and leaves the dictionary unchanged ([Apply](reactive-dictionaries.md#apply)).

Enumerating the dictionary, or `Entries.Keys` and `Entries.Values`, yields items from low to high under the key comparer. `Entries.Keys` and `Entries.Values` on the dictionary record a read of the whole dictionary, because they read `Entries` first. The same properties on a `Version` you already hold do not.

## Three kinds of dependency

### One key's presence: `ContainsKey`

```csharp
reactor.Add(() =>
{
    badge.Visible = scores.ContainsKey("Ada");
});
```

Inside a reaction, `ContainsKey` subscribes only to that key's presence. The reaction runs again when that key is added or removed (including when `Clear` removes it). Replacing the value does not rerun it. Adding, removing or replacing a different key does not rerun it. The key is matched with the comparer.

### One key's value: `TryGetValue` and the indexer

```csharp
reactor.Add(() =>
{
    if (scores.TryGetValue("Ada", out var score))
        label.Text = score.ToString();
});
```

Inside a reaction, `TryGetValue` subscribes to that key's value. The indexer getter does the same, then throws `KeyNotFoundException` when the key is absent. The reaction runs again when that key is added, removed, or its value changes. A different key does not rerun it.

A getter that throws still leaves the dependency in place. The exception is logged like any other exception from a reaction ([Errors and logging](errors-and-logging.md)), and the next change of that key's value runs the reaction again.

### The whole dictionary: `Entries`, `Count` and enumeration

```csharp
reactor.Add(() =>
{
    countLabel.Text = scores.Entries.Count.ToString();
});
```

`Entries` records a read on the dictionary itself, then returns the current `Version`. The reaction runs again after any real change: an `Add` or `Remove` that returns true, a `SetValue` that returns true, an indexer set that changes the picture, a `Clear` that had something to drop, or an `Apply` that returns true.

`Count` records the same kind of read. So does enumerating the dictionary (`foreach (var pair in scores)`), because that enumerator is `Entries`'s enumerator.

`Version` itself is a snapshot. `version.ContainsKey`, `version.TryGetValue`, the version indexer, `version.Count` and `foreach` over a version you already hold do not subscribe further. A held picture stays as it was when later writes publish a new one.

Outside a reaction, or inside `Reaction.Pause`, a read just reports the current picture and records no dependency ([Pausing](pausing.md)).

## Pictures: `Version`

Each successful change publishes a new `Version`. Unchanged structure is shared with the picture it was built from. A version does not point back at the older one, so a picture nobody holds can be collected. The public surface of a picture is:

```csharp
public sealed class Version : IReactiveDictionaryVersion<TKey, TValue>
{
    public int Count { get; }
    public bool ContainsKey(TKey key);
    public bool TryGetValue(TKey key, out TValue value);
    public TValue this[TKey key] { get; }
    public IEnumerable<TKey> Keys { get; }
    public IEnumerable<TValue> Values { get; }
    public DictChange<TKey, TValue>[] Diff(Version previous);
}
```

Hold a previous picture in a variable that lives across runs:

```csharp
var scores = new ReactiveSortedDictionary<string, int>();
var applied = new List<string>();
ReactiveSortedDictionary<string, int>.Version seen = null;

reactor.Add(() =>
{
    var current = scores.Entries;
    foreach (var change in current.Diff(seen))
        applied.Add(change.Kind + ":" + change.Key);
    seen = current;
});
```

`Diff` compares two pictures and returns the net `Added`, `Removed` and `Updated` entries as a `DictChange<TKey, TValue>[]`, in comparer order. It does not mark either picture as seen; storing `seen = current` is what remembers the picture you applied. `previous` is a picture of the same collection; a null `previous` counts as empty; a picture of another collection throws `ReactiveException`.

Writes that happen before the reaction next runs are coalesced into one run ([When reactions run](when-reactions-run.md)). `Diff(seen)` then reports the net change since the last stored picture. Setting `"a"` to `1` and then to `2` before the next run appears as one `Added` with value `2` when `"a"` was absent from the picture you kept, and as one `Updated` to `2` when `"a"` was already in that picture.

If a run returns before it updates `seen`, the next run still diffs against that older picture and applies everything that has happened since.

```csharp
public enum ChangeKind { Added, Removed, Updated }

public readonly struct DictChange<TKey, TValue>
{
    public ChangeKind Kind { get; }
    public TKey Key { get; }
    public TValue Value { get; }
    public TValue PreviousValue { get; }
}
```

`ChangeKind` and `DictChange<TKey, TValue>` are shared with `ReactiveDictionary<TKey, TValue>`.

`Value` is the value in the newer picture for `Added` and `Updated`, and the value that left for `Removed`. `PreviousValue` is the value that was replaced for `Updated`, and `default(TValue)` for `Added` and `Removed`. For `Updated` and `Removed`, `Key` is the instance from the picture you kept.

There is no separate "key appeared", "key disappeared" or "value changed" event. Those are `ContainsKey` or `TryGetValue` changing, or `ChangeKind.Added`, `ChangeKind.Removed` and `ChangeKind.Updated` from `Diff`.

---

*Key and value reads follow register recording (§7.1, cs 12.8–12.11); writing follows cs 12.5; `Apply` follows cs 12.17; versions and `Diff` follow cs 12.12–12.15 and cs 12.24–12.27; `IReactiveDictionary<TKey, TValue>` follows cs 12.1; construction follows cs 12.23. (§ = spec/semantics.md 0.10, cs = spec/semantics-cs.md 0.6)*

[← Reactive sorted sets](reactive-sorted-sets.md) · [Topics](../index.md) · [Reactive multisets →](reactive-multisets.md)
