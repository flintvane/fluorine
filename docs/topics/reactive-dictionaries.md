[← Reactive sets](reactive-sets.md) · [Topics](../index.md) · [Reactive sorted sets →](reactive-sorted-sets.md)

# 13. Reactive dictionaries

`ReactiveDictionary<TKey, TValue>` is a mutable dictionary that publishes immutable pictures of its entries. Fluorine has two kinds: `ReactiveHashedDictionary<TKey, TValue>`, with no order, and `ReactiveSortedDictionary<TKey, TValue>`, in key comparer order. Create a dictionary with `ReactiveDictionary<TKey, TValue>.Create`. Use the dictionary to add, replace, remove and look up keys. Use a `DictionaryVersion<TKey, TValue>` to enumerate what is there now, keep that picture across reaction runs, and compare it with a later picture.

A common way to expose both is a field for the dictionary and a property for the current picture:

```csharp
public ReactiveDictionary<string, int> Scores = ReactiveDictionary<string, int>.Create();
public DictionaryVersion<string, int> ScoreEntries => Scores.Entries;
```

`Scores` is where you call `Add`, `SetValue`, `Remove`, `Clear`, `ContainsKey` and `TryGetValue`. `ScoreEntries` (or any other read of `Entries`) is the picture you enumerate or pass to `Diff`.

`ReactiveDictionary<TKey, TValue>` derives from `Register`. Creating one does not need a scheduler.

## Creating a dictionary

```csharp
var empty = ReactiveDictionary<string, int>.Create();
var names = ReactiveDictionary<string, int>.Create((IEqualityComparer<string>)StringComparer.OrdinalIgnoreCase);
var ordered = ReactiveDictionary<string, int>.Create(preferSorting: true);
var ranked = ReactiveDictionary<string, int>.Create((IComparer<string>)StringComparer.OrdinalIgnoreCase);
names.SetValue("Ada", 1);
```

- `Create()` starts empty as a hashed dictionary, with `EqualityComparer<TKey>.Default`.
- `Create(IEqualityComparer<TKey>)` starts empty as a hashed dictionary with that comparer.
- `Create(IComparer<TKey>)` starts empty as a sorted dictionary with that comparer.
- `Create(preferSorting: true)` starts empty as a sorted dictionary when `TKey` is comparable, with `Comparer<TKey>.Default`.
- `Create(preferSorting: true)` returns a `ReactiveSortedDictionary<TKey, TValue>` when `TKey` is comparable, and a `ReactiveHashedDictionary<TKey, TValue>` otherwise.
- Keys on a hashed dictionary use that comparer's `Equals` and `GetHashCode`. Hash codes must stay stable while a key is present.
- Values use `object.Equals`, the same comparison a register uses ([Equality](equality.md)). Implementing `IEquatable<TValue>` alone does not count. An equal value is left as it was: the stored instance stays, and nothing is published.
- A null key is rejected. A null value is a valid entry when `TValue` can be null.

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

## Three kinds of dependency

### One key's presence: `ContainsKey`

```csharp
reactor.Add(() =>
{
    badge.Visible = scores.ContainsKey("Ada");
});
```

Inside a reaction, `ContainsKey` subscribes only to that key's presence. The reaction runs again when that key is added or removed (including when `Clear` removes it). Replacing the value does not rerun it. Adding, removing or replacing a different key does not rerun it.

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

`Entries` records a read on the dictionary itself, then returns the current `DictionaryVersion<TKey, TValue>`. The reaction runs again after any real change: an `Add` or `Remove` that returns true, a `SetValue` that returns true, an indexer set that changes the picture, a `Clear` that had something to drop, or an `Apply` that returns true.

`Count` records the same kind of read. So does enumerating the dictionary (`foreach (var pair in scores)`), because that enumerator is `Entries`'s enumerator. `Entries.Keys` and `Entries.Values` are the keys and values of that same picture; reading them on the dictionary also records a whole-dictionary read.

The picture itself is a snapshot. `version.ContainsKey`, `version.TryGetValue`, the version indexer, `version.Count` and `foreach` over a picture you already hold do not subscribe further.

Outside a reaction, or inside `Reaction.Pause`, a read just reports the current picture and records no dependency ([Pausing](pausing.md)).

## Pictures: `DictionaryVersion<TKey, TValue>`

Each successful change publishes a new `DictionaryVersion<TKey, TValue>`. Unchanged structure is shared with the picture it was built from. A version does not point back at the older one, so a picture nobody holds can be collected. The public surface of a picture is:

```csharp
public abstract class DictionaryVersion<TKey, TValue> : IReadOnlyDictionary<TKey, TValue>
{
    public int Count { get; }
    public bool ContainsKey(TKey key);
    public bool TryGetValue(TKey key, out TValue value);
    public TValue this[TKey key] { get; }
    public IEnumerable<TKey> Keys { get; }
    public IEnumerable<TValue> Values { get; }
    public DictChange<TKey, TValue>[] Diff(DictionaryVersion<TKey, TValue> previous);
}
```

Hold a previous picture in a variable that lives across runs:

```csharp
var scores = ReactiveDictionary<string, int>.Create();
var applied = new List<string>();
DictionaryVersion<string, int> seen = null;

reactor.Add(() =>
{
    var current = scores.Entries;
    foreach (var change in current.Diff(seen))
        applied.Add(change.Kind + ":" + change.Key);
    seen = current;
});
```

`Diff` compares two pictures and returns the net `Added`, `Removed` and `Updated` entries as a `DictChange<TKey, TValue>[]`. It does not mark either picture as seen; storing `seen = current` is what remembers the picture you applied. `previous` is a picture of the same collection; a null `previous` counts as empty; a picture of another collection throws `ReactiveException`.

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

`ChangeKind` and `DictChange<TKey, TValue>` are shared by both kinds of dictionary.

`Value` is the value in the newer picture for `Added` and `Updated`, and the value that left for `Removed`. `PreviousValue` is the value that was replaced for `Updated`, and `default(TValue)` for `Added` and `Removed`.

When the two pictures come from the same dictionary, they share the branches that did not change. `Diff` returns immediately when the structure is identical, and otherwise walks only the branches that differ.

There is no separate "key appeared", "key disappeared" or "value changed" event. Those are `ContainsKey` or `TryGetValue` changing, or `ChangeKind.Added`, `ChangeKind.Removed` and `ChangeKind.Updated` from `Diff`.

## Apply

`Apply` takes a sequence of `DictChange<TKey, TValue>` values, such as a `Diff`, and runs them as a recipe on this dictionary, in the same way as on a set. `Added` runs `Add`, `Removed` runs `Remove`, and `Updated` stores the given `Value`. Each step uses this dictionary's comparer, whatever dictionary the changes came from. The `Removed` steps run first, then the `Added` steps, then the `Updated` steps. A `Removed` or `Updated` of an absent key, or an `Added` of a present key, throws `ReactiveException` and leaves the dictionary unchanged.

`Apply` publishes one new picture when the contents change, and returns true in that case. It records no read. Whole-dictionary readers run once; a `ContainsKey` reaction runs for a key that was added or removed, and a `TryGetValue` or indexer reaction runs for a key that was added, removed or changed. A null sequence or a null key throws `ArgumentNullException`.

```csharp
var live = ReactiveDictionary<string, int>.Create();
var mirror = ReactiveDictionary<string, int>.Create((IComparer<string>)StringComparer.OrdinalIgnoreCase);
DictionaryVersion<string, int> seen = live.Entries;

live.SetValue("Ada", 1);
live.SetValue("Byron", 2);
var current = live.Entries;
mirror.Apply(current.Diff(seen));
seen = current;
```

`Apply` can be called from any thread.

## `ReactiveDictionary<TKey, TValue>`

`ReactiveDictionary<TKey, TValue>` is the shared surface for a hashed dictionary and a sorted dictionary. A method that takes that type works with either kind: it can call `Add`, `SetValue`, `Remove`, `Clear` and `Apply`, use `ContainsKey`, `TryGetValue` and the indexer, and read `Count`, `Keys`, `Values` and `Entries`.

`Entries` returns a `DictionaryVersion<TKey, TValue>`, the current picture. You can enumerate it, ask `Count`, `ContainsKey`, `TryGetValue`, `Keys` and `Values`, use the indexer, and `Diff` it against an earlier picture. `previous` is a picture of the same collection; a null `previous` counts as empty; a picture of another collection throws `ReactiveException`.

```csharp
static void ReportNew(
    ReactiveDictionary<string, int> scores,
    IEnumerable<KeyValuePair<string, int>> incoming,
    List<string> applied)
{
    DictionaryVersion<string, int> seen = scores.Entries;
    foreach (var pair in incoming)
        scores.SetValue(pair.Key, pair.Value);
    foreach (var change in scores.Entries.Diff(seen))
        applied.Add(change.Kind + ":" + change.Key);
}
```

`ReactiveDictionary<string, int>.Create()` and `ReactiveDictionary<string, int>.Create(preferSorting: true)` are both valid arguments. The `Diff` is between two pictures of the dictionary that was passed in.

---

*Key and value reads follow register recording (§7.1, cs 12.8–12.11); writing follows cs 12.5; `Apply` follows cs 12.17; versions and `Diff` follow cs 12.12–12.15; `ReactiveDictionary<TKey, TValue>` follows cs 12.1; `Create` follows cs 12.23; queued runs coalesce as usual (§4.4). (§ = spec/semantics.md 0.10, cs = spec/semantics-cs.md 0.6)*

[← Reactive sets](reactive-sets.md) · [Topics](../index.md) · [Reactive sorted sets →](reactive-sorted-sets.md)
