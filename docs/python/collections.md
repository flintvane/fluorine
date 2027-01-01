[← Schedulers and timing](schedulers-and-timing.md) · [Topics](../index.md) · [Errors and testing →](errors-and-testing.md)

# 5. Reactive collections

All ten Fluorine collections are included in the Python port.
Every collection is a `Register`, needs no scheduler to construct,
records no reads on writes,
and queues the reactions that depend on it.

| Collection | Snapshot class | Backing structure | Fine-grained subscriptions |
| --- | --- | --- | --- |
| `ReactiveList` | `ListVersion` | list | per index, element presence, count |
| `ReactiveArray` | `ArrayVersion` | fixed list | per index |
| `ReactiveQueue` | `tuple[T, ...]` | `collections.deque` | head, tail, count |
| `ReactiveSet` | `SetVersion` | insertion-ordered set | per element, count |
| `ReactiveSortedSet` | `SortedSetVersion` | persistent B+ tree | per element, count |
| `ReactiveHashedSet` | `HashedSetVersion` | persistent 32-way HAMT | per element, count |
| `ReactiveDictionary` | `DictionaryVersion` | insertion-ordered dict | per key, count |
| `ReactiveSortedDictionary` | `SortedDictionaryVersion` | persistent B+ tree | per key, count |
| `ReactiveHashedDictionary` | `HashedDictionaryVersion` | persistent 32-way HAMT | per key, count |
| `ReactiveMultiDictionary` | `MultiDictVersion` | dict of sets | per key, per (key, value), count |

## Pictures and `diff`

Every collection publishes an immutable **picture** on `.value`:
a `ListVersion`, `SetVersion`, `DictionaryVersion`, and so on,
or a tuple for `ReactiveQueue`.
Reading `.value` inside a reaction subscribes to the whole collection.
Reading a picture afterwards records nothing,
so a reaction can keep a picture and compare it with a later one.

`newer.diff(older)` returns the changes from `older` to `newer`
as frozen records tagged with a `ChangeKind`:

```python
from fluorine import ChangeKind

print(ChangeKind.ADDED.value, ChangeKind.REMOVED.value, ChangeKind.UPDATED.value)
```

Output:

```
added removed updated
```

Passing `None` as `older` compares against an empty collection.
For sets, dictionaries, and multi-dictionaries,
a picture from a different collection instance raises `ReactiveException`.
The `.value` of a collection is read-only;
change a collection through its methods.

The examples below use `Scheduler("main")`,
and `scheduler.run(lambda: None)` waits for the queued reactions.
See the [overview](index.md).

## Sequences

### ReactiveList (`ListVersion`)

A variable-length sequence with per-index and per-element subscriptions.

```python
from fluorine import ReactiveList, Reactor, Scheduler

scheduler = Scheduler("main")
reactor = Reactor(scheduler)

names = ReactiveList(["Ada", "Grace"])
before = names.value                  # keep a picture

reactor.add(lambda: print("names:", list(names.value)))
reactor.add(lambda: print("second name:", names[1]))
reactor.add(lambda: print("has Grace:", names.contains("Grace")))
scheduler.run(lambda: None)

names.append("Margaret")
scheduler.run(lambda: None)
names.insert(1, "Katherine")
scheduler.run(lambda: None)
names[0] = "Augusta"                  # index 1 unchanged: second-name reaction stays quiet
scheduler.run(lambda: None)
names.remove("Grace")
scheduler.run(lambda: None)

for change in names.value.diff(before):
    print(change.kind.value, change.index, change.value, change.old_value)

scheduler.shutdown()
scheduler.wait_finished()
```

Output:

```
names: ['Ada', 'Grace']
second name: Grace
has Grace: True
names: ['Ada', 'Grace', 'Margaret']
second name: Katherine
names: ['Ada', 'Katherine', 'Grace', 'Margaret']
names: ['Augusta', 'Katherine', 'Grace', 'Margaret']
has Grace: False
names: ['Augusta', 'Katherine', 'Margaret']
updated 0 Augusta Ada
updated 1 Katherine Grace
added 2 Margaret None
```

- **Whole-list reads:** `names.value`, `len(names)`, `names.count`, `names.index_of(item)`, and `for` loops subscribe to the whole list.
- **Per-index reads:** `names[index]` and `names.at(index)` subscribe to that index. An insert or removal notifies a watched index only when the value at that index changes.
- **Presence reads:** `names.contains(item)` and `item in names` subscribe to whether `item` occurs.
- **Writes:** `append(item)` (also `add(item)`), `insert(index, item)`, `names[index] = value`, `set_at(index, value)`, `remove(item)`, `remove_at(index)`, `pop(index=-1)`, and `clear()`. Like Python's `list.pop`, `pop` counts negative indexes from the end (`-1` is the last item) and raises `IndexError` for an index outside the list.
- **Diff:** each `ListChange` has `kind`, `index`, `value`, and `old_value`. The diff compares positions, so an insert shows up as updates at the shifted positions plus an addition at the end.

Indexing a list with a negative index, as in `items[-1]` or `items.at(-1)`,
raises `IndexError` and records nothing.
`pop` is the exception: it counts negative indexes from the end.
An index past the end records that index and then raises `IndexError`,
so a later append that fills the slot wakes the reaction:

```python
from fluorine import ReactiveList, Reactor, Scheduler

scheduler = Scheduler("main")
reactor = Reactor(scheduler)
items = ReactiveList(["a"])

def show_third():
    try:
        print("third:", items[2])
    except IndexError:
        print("third: missing")

reactor.add(show_third)
scheduler.run(lambda: None)
items.append("b")          # index 2 still missing, but the value there is still absent
scheduler.run(lambda: None)
items.append("c")          # fills index 2
scheduler.run(lambda: None)

scheduler.shutdown()
scheduler.wait_finished()
```

Output:

```
third: missing
third: c
```

### ReactiveArray (`ArrayVersion`)

A fixed-length row of slots with per-slot subscriptions.

```python
from fluorine import ReactiveArray

board = ReactiveArray(3, fill=".")
board[0] = "X"
board.set_at(2, "O")
print(list(board.value), board.count)

before = board.value
board[1] = "X"
for change in board.value.diff(before):
    print(change.kind.value, change.index, change.value, change.old_value)
```

Output:

```
['X', '.', 'O'] 3
updated 1 X .
```

`ReactiveArray(4)` creates 4 slots filled with `None`,
and `ReactiveArray(["a", "b", "c"])` creates 3 slots.
`board[index]` subscribes to that slot only:

```python
from fluorine import ReactiveArray, Reactor, Scheduler

scheduler = Scheduler("main")
reactor = Reactor(scheduler)

board = ReactiveArray([".", ".", "."])
reactor.add(lambda: print("slot 1:", board[1]))
scheduler.run(lambda: None)
board[0] = "X"             # another slot: no run
scheduler.run(lambda: None)
board[1] = "O"             # this slot: runs
scheduler.run(lambda: None)

scheduler.shutdown()
scheduler.wait_finished()
```

Output:

```
slot 1: .
slot 1: O
```

`board.value` and `for` loops subscribe to the whole array.
`board.count` and `len(board)` return the fixed length without subscribing.

### ReactiveQueue

A reactive double-ended queue.
Its picture is a tuple, and it has no `diff`.

```python
from fluorine import ReactiveQueue, Reactor, Scheduler

scheduler = Scheduler("main")
reactor = Reactor(scheduler)

jobs = ReactiveQueue(["build"])

def show_next():
    try:
        print("next job:", jobs.peek_front())   # subscribes to the head
    except IndexError:
        print("no jobs")

reactor.add(show_next)
reactor.add(lambda: print("jobs waiting:", jobs.count))
scheduler.run(lambda: None)

jobs.push_back("test")        # head unchanged: only the count changes
scheduler.run(lambda: None)
jobs.push_front("deploy")     # new head
scheduler.run(lambda: None)
print("done:", jobs.pop_front())
scheduler.run(lambda: None)
print("contents:", jobs.value)

scheduler.shutdown()
scheduler.wait_finished()
```

Output:

```
next job: build
jobs waiting: 1
jobs waiting: 2
jobs waiting: 3
next job: deploy
done: deploy
jobs waiting: 2
next job: build
contents: ('build', 'test')
```

- **Head and tail subscriptions:** `peek_front`, `pop_front`, and `try_pop_front` subscribe to the head, also when the queue is empty. `peek_back`, `pop_back`, and `try_pop_back` subscribe to the tail.
- **Count subscription:** `jobs.count` and `len(jobs)` subscribe to the number of elements.
- **Results:** `try_pop_front()` and `try_pop_back()` return `(taken, item)`, or `(False, None)` when the queue is empty. `pop_front()` and `pop_back()` raise `IndexError` when it is empty.
- **Writes:** `push_back(item)`, `push_front(item)`, and `clear()`.

## Sets

All three set classes publish their picture on `.value`.
Each supports `count`, `contains(item)` (a membership subscription for that element),
`add(item)`, `remove(item)`, `clear()`, `set(items)`, `apply(changes)`, and `for` loops.

| Class | Picture | Order | Options |
| --- | --- | --- | --- |
| `ReactiveSet` | `SetVersion` | insertion order | `name`, `equals` |
| `ReactiveSortedSet` | `SortedSetVersion` | sorted by `compare` | `name`, `compare` |
| `ReactiveHashedSet` | `HashedSetVersion` | hash order | `name`, `equals`, `hash_fn` |

```python
from fluorine import ReactiveHashedSet, ReactiveSet, ReactiveSortedSet, Reactor, Scheduler

scheduler = Scheduler("main")
reactor = Reactor(scheduler)

online = ReactiveSet(["ada", "grace"])
reactor.add(lambda: print("online:", sorted(online.value)))
reactor.add(lambda: print("is grace online:", online.contains("grace")))
scheduler.run(lambda: None)

before = online.value
online.add("margaret")
scheduler.run(lambda: None)
online.remove("grace")
scheduler.run(lambda: None)
online.add("ada")             # already present: nothing changes
scheduler.run(lambda: None)

for change in online.value.diff(before):
    print(change.kind.value, change.item)

scores = ReactiveSortedSet([30, 10, 20])
print("sorted:", list(scores.value))
print("lowest:", scores[0])
picture = scores.value
scores.add(25)
print(picture.count, "->", scores.value.count)
for change in scores.value.diff(picture):
    print(change.kind.value, change.item)

seen = ReactiveHashedSet(["/home", "/about"])
print("seen /about:", seen.contains("/about"), "size:", seen.count)

scheduler.shutdown()
scheduler.wait_finished()
```

Output:

```
online: ['ada', 'grace']
is grace online: True
online: ['ada', 'grace', 'margaret']
is grace online: False
online: ['ada', 'margaret']
added margaret
removed grace
sorted: [10, 20, 30]
lowest: 10
3 -> 4
added 25
seen /about: True size: 2
```

- `add` and `remove` return `True` when the set changed.
- `set(items)` makes the contents equal to `items` in one write.
- Each `SetChange` has `kind` and `item`.
- `ReactiveSortedSet` supports indexing by position: `scores[0]` and `scores.at(0)`.
- `ReactiveHashedSet` needs hashable elements.

## Dictionaries

All three dictionary classes publish their picture on `.value`.

| Class | Picture | Order | Options |
| --- | --- | --- | --- |
| `ReactiveDictionary` | `DictionaryVersion` | insertion order | `name`, `value_equals` |
| `ReactiveSortedDictionary` | `SortedDictionaryVersion` | sorted by `compare` | `name`, `compare`, `value_equals` |
| `ReactiveHashedDictionary` | `HashedDictionaryVersion` | hash order | `name`, `hash_fn`, `key_equals`, `value_equals` |

```python
from fluorine import (
    ReactiveDictionary,
    ReactiveHashedDictionary,
    ReactiveSortedDictionary,
    Reactor,
    Scheduler,
)

scheduler = Scheduler("main")
reactor = Reactor(scheduler)

prices = ReactiveDictionary({"apple": 3, "pear": 2})
reactor.add(lambda: print("apple costs", prices.get("apple")))
reactor.add(lambda: print("has pear:", prices.contains_key("pear")))
scheduler.run(lambda: None)

before = prices.value
prices["apple"] = 4           # value change: presence of pear unaffected
scheduler.run(lambda: None)
prices["plum"] = 5
scheduler.run(lambda: None)
del prices["pear"]
scheduler.run(lambda: None)

for change in prices.value.diff(before):
    print(change.kind.value, change.key, change.value, change.old_value)
print(prices.items())

by_name = ReactiveSortedDictionary({"pear": 2, "apple": 3, "plum": 5})
print("sorted keys:", by_name.value.keys)

cache = ReactiveHashedDictionary([("user:1", "Ada"), ("user:2", "Grace")])
found, name = cache.try_get_value("user:2")
print("found:", found, name)

scheduler.shutdown()
scheduler.wait_finished()
```

Output:

```
apple costs 3
has pear: True
apple costs 4
has pear: False
updated apple 4 3
added plum 5 None
removed pear None 2
(('apple', 4), ('plum', 5))
sorted keys: ('apple', 'pear', 'plum')
found: True Grace
```

- **Construction:** a `dict` or an iterable of `(key, value)` pairs.
- **Whole-dictionary reads:** `value`, `count`, `keys()`, `values()`, `items()`, and `for` loops subscribe to the whole dictionary.
- **Per-key reads:** `prices[key]`, `get(key, default=None)`, and `try_get_value(key)` subscribe to that key's value. `prices[key]` raises `KeyError` for a missing key, after subscribing. `try_get_value` returns `(found, value)`.
- **Presence reads:** `contains_key(key)` and `key in prices` subscribe to presence only, on `ReactiveDictionary`, `ReactiveSortedDictionary`, and `ReactiveHashedDictionary`, so replacing the value of that key does not wake them.
- **Writes:** `prices[key] = value`, `set(key, value)`, `remove(key)`, `del prices[key]`, `clear()`, and `apply(changes)`. `set` returns `True` when the dictionary changed.
- **Diff:** each `DictChange` has `kind`, `key`, `value`, and `old_value`.

## ReactiveMultiDictionary (`MultiDictVersion`)

Maps each key to a non-empty set of values.
The picture is published on `.value`.

```python
from fluorine import ReactiveMultiDictionary

tags = ReactiveMultiDictionary([("p1", "python"), ("p1", "reactive")])
before = tags.value

tags.add("p2", "web")
tags.add("p1", "docs")
tags.remove("p1", "python")

print("tags of p1:", tags.get_values("p1"))
print("keys:", tags.count, "pairs:", tags.value.total_count)

for change in tags.value.diff(before):
    print(change.kind.value, change.key, change.value)

tags.remove_key("p1")         # removes the key and all its tags
print(list(tags.value))
```

Output:

```
tags of p1: ('reactive', 'docs')
keys: 2 pairs: 3
added p1 docs
removed p1 python
added p2 web
[('p2', 'web')]
```

- **Whole-collection reads:** `value`, `count` (the number of keys), and `for` loops over `(key, value)` pairs.
- **Fine-grained reads:** `contains_key(key)` (key presence), `get_values(key)` and `tags[key]` (the values of one key, as a tuple), and `contains(key, value)` (one pair).
- **Writes:** `add(key, value)`, `remove(key, value)`, `remove_key(key)`, `clear()`, `set(pairs)`, and `apply(changes)`.
- **Diff:** each `MultiDictChange` has `kind`, `key`, and `value`.
- **Options:** `name`, `key_equals`, `value_equals`, `key_compare`, and `value_compare`. With `value_compare`, `get_values` returns the values in that order.

## Applying changes

`apply(changes)` applies a sequence of change records as one write.
Removals are applied first, then additions, then updates.
It returns `True` when the collection changed.
An invalid change, such as removing an element that is absent,
raises `ReactiveException`.

```python
from fluorine import ChangeKind, ReactiveSet, SetChange

selection = ReactiveSet(["red", "green"])
selection.apply([
    SetChange(ChangeKind.REMOVED, "red"),
    SetChange(ChangeKind.ADDED, "blue"),
])
print(sorted(selection.value))
```

Output:

```
['blue', 'green']
```

The changes returned by `diff` can be passed to `apply`
on another collection of the same kind.

[← Schedulers and timing](schedulers-and-timing.md) · [Topics](../index.md) · [Errors and testing →](errors-and-testing.md)
