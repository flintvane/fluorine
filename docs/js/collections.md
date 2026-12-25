[← Errors and testing with FakeClock](errors-and-testing.md) · [Topics](../index.md) · [Browser demo: Three.js balls and arrows →](demo.md)

# 6. Reactive collections

Fluorine for JavaScript includes all ten reactive collections. Every collection extends `Register`, needs no scheduler to construct, records no reads on writes, and notifies reactions on their schedulers.

Most collections publish an immutable **picture** (a frozen version object) that you can enumerate, store across reaction runs, and pass to `diff(previous)` to get the net changes since an earlier picture. Reading a picture records nothing.

## ChangeKind

`diff` and `apply` use the frozen enum `ChangeKind`:

```js
import { ChangeKind } from "./src/index.js";

ChangeKind.added    // "added"
ChangeKind.removed  // "removed"
ChangeKind.updated  // "updated"
```

## Sequences

### ReactiveArray (`ArrayVersion`)

Fixed-length row of slots.

```js
import { ReactiveArray } from "./src/index.js";

const row = new ReactiveArray(4);                       // 4 slots initialized to undefined
const fixed = new ReactiveArray(["a", "b", "c"]);       // 3 slots
```

- **Whole-array reads:** `row.value` (returns `ArrayVersion`), `row.count`, `row.length`, and `for...of` subscribe to the whole array.
- **Per-slot reads:** `row.get(index)` and `row.at(index)` subscribe to that slot only.
- **Writes:** `row.set(index, value)`, `row.setValue(index, value)`, and `row.exchange(index, value)` (returns `{ changed, oldValue }`). Writing an equal value triggers nothing.
- **Diff:** `newer.diff(older)` returns frozen `{ kind, index, value, previous? }` entries (`previous` is present on `updated`).
- **Options:** `{ name, equals }` (default `Object.is`).

### ReactiveList (`ListVersion`)

Variable-length sequence with per-index and per-element presence subscriptions.

```js
import { ReactiveList } from "./src/index.js";

const items = new ReactiveList(["Ada", "Grace"]);
items.add("Margaret");
items.insert(1, "Katherine");
items.set(0, "Augusta");
items.remove("Grace");
items.removeAt(0);
items.clear();
```

- **Whole-list reads:** `items.value` (returns `ListVersion`), `items.count`, `items.indexOf(item)`, and `for...of` subscribe to the whole list.
- **Per-index reads:** `items.get(index)` and `items.at(index)` subscribe to that index. An insert or removal notifies a watched index at or after the edit only when the value now at that index differs. Reading an index past the end records that position before throwing `RangeError`, so a later insert that fills it wakes the reaction.
- **Presence reads:** `items.contains(item)` subscribes to whether `item` occurs (zero vs. non-zero).
- **Diff:** `newer.diff(older)` returns frozen `{ kind, index, value, previous? }` entries.
- **Options:** `{ name, equals }` (default `Object.is`).

### ReactiveQueue

Reactive double-ended queue, FIFO by default. Elements are taken rather than held as a picture, so there is no version and no `diff`.

```js
import { ReactiveQueue } from "./src/index.js";

const q = new ReactiveQueue(["first", "second"]);
q.pushBack("third");
q.pushFront("urgent");

const { taken, item } = q.tryPopFront(); // { taken: true, item: "urgent" }
const last = q.popBack();                // "third" (throws Error if empty)
```

- **Head and tail subscriptions:** `popFront` / `tryPopFront` subscribe to the head (including when empty); `popBack` / `tryPopBack` subscribe to the tail.
- **Count subscription:** `q.count` subscribes to the number of elements.
- **Writes:** `pushBack(item)`, `pushFront(item)`, and `clear()` record no reads. A push at one end wakes the other end only when the queue was empty; a pop that empties the queue wakes both ends.

## Sets

All three set classes expose their current picture through `.values` (reading `.value` throws `TypeError`). Each supports `count`, `contains(item)` (per-element membership subscription), `add(item)`, `remove(item)`, `clear()`, `set(items)`, `apply(changes)`, and `for...of`.

| Class | Picture | Backing & ordering | Options |
| --- | --- | --- | --- |
| `ReactiveSet` | `SetVersion` | Insertion order (default) or sorted when `compare` is passed | `{ name, equals, compare }` |
| `ReactiveSortedSet` | `SortedSetVersion` | Persistent B+ tree, always sorted by `compare` | `{ name, compare }` |
| `ReactiveHashedSet` | `HashedSetVersion` | Persistent 32-way hash trie | `{ name, equals, hash }` |

```js
import { ReactiveSet, ReactiveSortedSet, ReactiveHashedSet } from "./src/index.js";

const tags = new ReactiveSet(["js", "reactive"]);
const ranked = new ReactiveSortedSet([3, 1, 2]);
const hashed = new ReactiveHashedSet(["Ada", "Grace"]);

const before = ranked.values;
ranked.add(0);
const changes = ranked.values.diff(before);
// [{ kind: "added", item: 0 }]
```

- **`diff(previous)`:** returns frozen `{ kind, item, previous? }` entries (`previous` is present on `updated`). Passing `null` or `undefined` treats the previous picture as empty. Comparing pictures from different set instances throws `ReactiveException`.
- **`apply(changes)`:** validates and applies an iterable of change objects in one step.

## Dictionaries

All three dictionary classes expose their current picture through `.entries` (reading `.value` throws `TypeError`). Keys must not be `null`.

| Class | Picture | Backing & ordering | Options |
| --- | --- | --- | --- |
| `ReactiveDictionary` | `DictionaryVersion` | Insertion order (default) or sorted when `keyCompare` is passed | `{ name, keyEquals, keyCompare, valueEquals }` |
| `ReactiveSortedDictionary` | `SortedDictionaryVersion` | Persistent B+ tree, always sorted by `compare` | `{ name, compare, valueEquals }` |
| `ReactiveHashedDictionary` | `HashedDictionaryVersion` | Persistent 32-way hash trie | `{ name, keyEquals, keyHash, valueEquals }` |

```js
import { ReactiveDictionary } from "./src/index.js";

const scores = new ReactiveDictionary([["Ada", 10], ["Grace", 12]]);
scores.set("Ada", 15);           // inserts or replaces
scores.add("Margaret", 20);      // inserts only if absent
scores.containsKey("Ada");       // subscribes to presence only
scores.tryGetValue("Ada");       // { found: true, value: 15 }, subscribes to key value
scores.get("Ada");               // 15 (throws Error if absent, after subscribing)
scores.remove("Grace");
```

- **Whole-dictionary reads:** `entries`, `count`, `keys`, `values`, and `for...of` (yielding `[key, value]` pairs) subscribe to the whole dictionary.
- **Per-key reads:** `containsKey(key)` subscribes to presence only (value replacements do not wake it); `tryGetValue(key)` and `get(key)` subscribe to that key's value and presence.
- **Writes:** `set(key, value)`, `setValue(key, value)`, `exchange(key, value)`, `add(key, value)`, `remove(key)`, `clear()`, and `apply(changes)`.
- **Diff:** `newer.diff(older)` returns frozen `{ kind, key, value, previousValue? }` entries.

## ReactiveMultiDictionary (`MultiDictVersion`)

Maps each key to a non-empty set of values. Expose the current picture through `.entries`. Keys must not be `null`.

```js
import { ReactiveMultiDictionary } from "./src/index.js";

const tagsByPost = new ReactiveMultiDictionary([
  ["p1", "js"],
  ["p1", "reactive"],
]);
tagsByPost.add("p2", "web");
tagsByPost.tryGetValues("p1");   // { found: true, values: SetVersion }
tagsByPost.contains("p1", "js"); // subscribes to that (key, value) pair only
tagsByPost.remove("p1", "js");   // removes one pair
tagsByPost.remove("p1");         // removes the whole key and all its values
```

- **Whole-collection reads:** `entries`, `count` (total pairs), `keyCount`, `keys`, and `for...of` (yielding `[key, value]` pairs).
- **Fine-grained reads:** `containsKey(key)` (key presence), `tryGetValues(key)` (value set for one key), and `contains(key, value)` (one pair's presence).
- **Writes:** `add(key, value)`, `remove(key, value)`, `remove(key)`, `clear()`, `set(pairs)`, and `apply(changes)` (accepts `added` and `removed` changes).
- **Diff:** `newer.diff(older)` returns frozen `{ kind, key, value }` pair changes.
- **Options:** `{ name, keyEquals, keyCompare, valueEquals, valueCompare }`.

[← Errors and testing with FakeClock](errors-and-testing.md) · [Topics](../index.md) · [Browser demo: Three.js balls and arrows →](demo.md)
