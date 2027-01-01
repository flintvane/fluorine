[← Schedulers and timing](schedulers-and-timing.md) · [Topics](../index.md) · [Errors and testing →](errors-and-testing.md)

# 5. Reactive collections

All ten Fluorine collections are included in the Python port:

| Collection | Snapshot class | Backing structure | Fine-grained subscriptions |
| --- | --- | --- | --- |
| `ReactiveList` | `ListVersion` | list | per index, element presence, count |
| `ReactiveArray` | `ArrayVersion` | fixed list | per index |
| `ReactiveQueue` | `tuple[T, ...]` | `collections.deque` | head, tail, count |
| `ReactiveSet` | `SetVersion` | set | per element, count |
| `ReactiveSortedSet` | `SortedSetVersion` | persistent B+ tree | per element, count |
| `ReactiveHashedSet` | `HashedSetVersion` | persistent 32-way HAMT | per element, count |
| `ReactiveDictionary` | `DictionaryVersion` | dict | per key, count |
| `ReactiveSortedDictionary` | `SortedDictionaryVersion` | persistent B+ tree | per key, count |
| `ReactiveHashedDictionary` | `HashedDictionaryVersion` | persistent 32-way HAMT | per key, count |
| `ReactiveMultiDictionary` | `MultiDictVersion` | dict of sets | per key, per (key, value), count |

Every snapshot exposes `diff(previous)` returning typed change records tagged with `ChangeKind.ADDED`, `ChangeKind.REMOVED`, or `ChangeKind.UPDATED`. Reading a snapshot never records dependencies.

[← Schedulers and timing](schedulers-and-timing.md) · [Topics](../index.md) · [Errors and testing →](errors-and-testing.md)
