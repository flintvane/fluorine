# JavaScript test parity

Maps every one of the 332 test cases from `js/test/*.js` to its Java counterpart or deliberate Java difference.
Status is one of: `ported`, `merged into` (one Java test covers related JS cases of the same behaviour), or `deliberate difference` (also documented in `java/README.md`).

## execute.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| runs inline and returns before queued work | ported | `ExecuteTest` |
| runs inside a paused reaction and restores the outer pause | ported | `ExecuteTest` |
| refuses to run while another reaction is recording | merged into | `ExecuteTest` |
| refuses to run while another scheduler is current | ported | `ExecuteTest` |
| does nothing once shutdown has begun | ported | `ExecuteTest` |
| records reads, logs exceptions, and starts unpaused | ported | `ExecuteTest` |
| restores the outer reaction after an inner exception | ported | `ExecuteTest` |
| merges a nested run of the same reaction into the outer run | merged into | `ExecuteTest` |
| keeps a different inline reaction's reads separate | ported | `ExecuteTest` |
| runs the lambda once per nested call and queues one run after the outermost | ported | `ExecuteTest` |
| replaces a waiting run, then a later trigger queues one new run | ported | `ExecuteTest` |
| runs nothing when the reaction is disposed | ported | `ExecuteTest` |

## reaction.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| follows the full-name example, including a branch that drops a dependency | merged into | `ReactionTest` |
| keeps a subscription when the register is read both normally and paused | ported | `ReactionTest` |
| drops a register that is read only inside pause | merged into | `ReactionTest` |
| sees its own write at once and queues one later run | ported | `ReactionTest` |
| coalesces triggers that arrive before the run and keeps the first queue position | ported | `ReactionTest` |
| sends a self-trigger to the end of the queue | ported | `ReactionTest` |
| sees several writes from one reaction together | ported | `ReactionTest` |
| reports current and recording around a pause | merged into | `ReactionTest` |
| resumes after a scope is disposed and ignores a second dispose | merged into | `ReactionTest` |
| returns a paused read and restores recording when the function throws | ported | `ReactionTest` |
| nests pauses and ends an undisposed pause with the run | merged into | `ReactionTest` |
| does nothing outside a reaction | ported | `ReactionTest` |
| still triggers writes made while paused | ported | `ReactionTest` |
| treats a null lambda as empty and ignores null actions | ported | `ReactionTest` |
| detaches a disposed reaction, including a run that was already queued | merged into | `ReactionTest` |
| finishes a run that disposes itself and ignores reads after that | ported | `ReactionTest` |
| keeps registers read before an exception and keeps the loop going | merged into | `ReactionTest` |
| logs a rejected promise returned by a lambda | deliberate difference | Java reactions take `Runnable` (void) rather than returning a Promise/CompletableFuture; see README Async |
| logs a queued action and continues with the next item | merged into | `ReactionTest` |
| disposes every reaction on clear and on reactor dispose | ported | `ReactionTest` |

## reactiveArray.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| starts from a length or an iterable and does not need a scheduler | merged into | `collections/ReactiveArrayTest` |
| copies an iterable and keeps later edits of the source off the array | merged into | `collections/ReactiveArrayTest` |
| rejects a missing source, null, a non-iterable, a bad length, and bad options | ported | `collections/ReactiveArrayTest` |
| keeps a name and compares slots with a custom equals | ported | `collections/ReactiveArrayTest` |
| does not subscribe or notify while it is constructed | merged into | `collections/ReactiveArrayTest` |
| replaces one slot and leaves the others where they are | merged into | `collections/ReactiveArrayTest` |
| keeps an equal write and the stored instance | ported | `collections/ReactiveArrayTest` |
| treats NaN as equal and -0 as distinct from 0 | merged into | `collections/ReactiveArrayTest` |
| rejects an index outside the array and publishes nothing | merged into | `collections/ReactiveArrayTest` |
| walks a snapshot, so a write during iteration does not change the walk | ported | `collections/ReactiveArrayTest` |
| refuses whole-array assignment | merged into | `collections/ReactiveArrayTest` |
| lets a throwing equals reach the writer and store nothing | merged into | `collections/ReactiveArrayTest` |
| reruns whole-array readers when a slot changes, not on an equal write | merged into | `collections/ReactiveArrayTest` |
| notifies only the slot that changed | ported | `collections/ReactiveArrayTest` |
| treats -0 as slot 0 and does not subscribe an index that can never exist | merged into | `collections/ReactiveArrayTest` |
| reports an uncaught out-of-range read and does not subscribe it | ported | `collections/ReactiveArrayTest` |
| enumeration subscribes to the whole array, even when the walk stops early | ported | `collections/ReactiveArrayTest` |
| does not subscribe when code reads a picture | merged into | `collections/ReactiveArrayTest` |
| coalesces several writes into one scheduled run and does not run them inline | merged into | `collections/ReactiveArrayTest` |
| a reaction that writes without reading is not scheduled again | merged into | `collections/ReactiveArrayTest` |
| sees the final picture when a run writes several times | merged into | `collections/ReactiveArrayTest` |
| does not subscribe a read made while recording is paused | merged into | `collections/ReactiveArrayTest` |
| does not run a disposed reaction, including one already queued | merged into | `collections/ReactiveArrayTest` |
| does not run reactions after the reactor is disposed | merged into | `collections/ReactiveArrayTest` |
| keeps an old picture intact after later writes | merged into | `collections/ReactiveArrayTest` |
| reuses the picture when a write is equal | ported | `collections/ReactiveArrayTest` |
| diffs updated slots in index order, and added or removed only across lengths | merged into | `collections/ReactiveArrayTest` |
| treats a null previous as empty and rejects a foreign value | merged into | `collections/ReactiveArrayTest` |

## reactiveDictionary.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| starts empty or from entries and does not need a scheduler | merged into | `collections/ReactiveDictionaryTest` |
| copies an iterable and keeps later edits of the source off the dictionary | ported | `collections/ReactiveDictionaryTest` |
| rejects null, a non-iterable, a bad entry, a null key, and bad options | merged into | `collections/ReactiveDictionaryTest` |
| keeps a name, the first key instance, and compares values with valueEquals | merged into | `collections/ReactiveDictionaryTest` |
| orders keys with compare and does not consult keyEquals | deliberate difference | Java uses `ReactiveSortedDictionary` for sorted ordering rather than a `compare` option on `ReactiveDictionary` |
| does not subscribe or notify while it is constructed | merged into | `collections/ReactiveDictionaryTest` |
| adds, replaces, and removes keys, and keeps insertion order | merged into | `collections/ReactiveDictionaryTest` |
| stores null and undefined, and tells a missing key from a stored undefined | deliberate difference | Java has no `undefined`; `null` is the only absent value (distinguished from a missing key by `containsKey`/`tryGet`) |
| treats NaN as one key and -0 as distinct from 0 | merged into | `collections/ReactiveDictionaryTest` |
| keeps the stored key when a value is replaced | ported | `collections/ReactiveDictionaryTest` |
| rejects a null key and a bad apply without publishing | ported | `collections/ReactiveDictionaryTest` |
| applies removed, then added, then updated, as one net change | ported | `collections/ReactiveDictionaryTest` |
| walks a snapshot, so a write during iteration does not change the walk | merged into | `collections/ReactiveDictionaryTest` |
| refuses whole-dictionary assignment | ported | `collections/ReactiveDictionaryTest` |
| lets a throwing comparer reach the writer and store nothing | ported | `collections/ReactiveDictionaryTest` |
| reruns whole-dictionary readers when the picture changes, not on an equal write | merged into | `collections/ReactiveDictionaryTest` |
| splits presence from the value, and leaves another key alone | ported | `collections/ReactiveDictionaryTest` |
| subscribes a missing key and runs again when that key appears | merged into | `collections/ReactiveDictionaryTest` |
| subscribes get before it throws for a missing key | ported | `collections/ReactiveDictionaryTest` |
| clear notifies keys that were present and leaves an absent key alone | merged into | `collections/ReactiveDictionaryTest` |
| apply notifies presence only for keys the net change adds or removes | ported | `collections/ReactiveDictionaryTest` |
| enumeration and keys subscribe to the whole dictionary | ported | `collections/ReactiveDictionaryTest` |
| does not subscribe when code reads a picture | ported | `collections/ReactiveDictionaryTest` |
| coalesces several writes into one scheduled run and does not run them inline | merged into | `collections/ReactiveDictionaryTest` |
| a reaction that writes without reading is not scheduled again | merged into | `collections/ReactiveDictionaryTest` |
| sees the final picture when a run writes several times | merged into | `collections/ReactiveDictionaryTest` |
| does not subscribe a read made while recording is paused | merged into | `collections/ReactiveDictionaryTest` |
| does not run a disposed reaction, including one already queued | merged into | `collections/ReactiveDictionaryTest` |
| does not run reactions after the reactor is disposed | merged into | `collections/ReactiveDictionaryTest` |
| keeps an old picture intact after later writes | merged into | `collections/ReactiveDictionaryTest` |
| reuses the picture when a write is equal | merged into | `collections/ReactiveDictionaryTest` |
| diffs unsorted changes as removals and updates, then additions | merged into | `collections/ReactiveDictionaryTest` |
| diffs a sorted dictionary in key order | deliberate difference | Java uses `ReactiveSortedDictionary` for sorted ordering rather than a `compare` option on `ReactiveDictionary` |
| treats a null previous as empty and rejects a picture from another dictionary | ported | `collections/ReactiveDictionaryTest` |

## reactiveHashedDictionary.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| constructs empty or from entries, keeping first value and rejecting null keys | merged into | `collections/ReactiveHashedDictionaryTest` & `HashTrieTest` |
| follows custom keyEquals/keyHash (including constant/negative hashes) and keeps stored key | ported | `collections/ReactiveHashedDictionaryTest` & `HashTrieTest` |
| diffs accurately across collisions, shares untouched branches, and rejects cross-owner diff | ported | `collections/ReactiveHashedDictionaryTest` & `HashTrieTest` |
| supports atomic apply and matches a reference Map under constant hash + random edits | ported | `collections/ReactiveHashedDictionaryTest` & `HashTrieTest` |
| subscribes granularly to presence, value, paused reads, and get-before-throw | merged into | `collections/ReactiveHashedDictionaryTest` & `HashTrieTest` |
| exposes Version static property | merged into | `collections/ReactiveHashedDictionaryTest` & `HashTrieTest` |

## reactiveHashedSet.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| constructs empty or from items, keeping first instance and supporting null/NaN/objects | merged into | `collections/ReactiveHashedSetTest` & `HashTrieTest` |
| follows custom equals and hash, including constant and negative hashes | ported | `collections/ReactiveHashedSetTest` & `HashTrieTest` |
| works with custom equals even when hash is omitted | merged into | `collections/ReactiveHashedSetTest` & `HashTrieTest` |
| reports net added, removed, and updated (replaced instance) in diff | ported | `collections/ReactiveHashedSetTest` & `HashTrieTest` |
| matches a reference Set across 400 randomized edits with mixed hashes | ported | `collections/ReactiveHashedSetTest` & `HashTrieTest` |
| triggers whole-set and per-element presence reactions accurately | merged into | `collections/ReactiveHashedSetTest` & `HashTrieTest` |
| exposes Version static property | merged into | `collections/ReactiveHashedSetTest` & `HashTrieTest` |

## reactiveList.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| starts empty or from an iterable and does not need a scheduler | merged into | `collections/ReactiveListTest` |
| copies an iterable and keeps later edits of the source off the list | ported | `collections/ReactiveListTest` |
| rejects null, a non-iterable, and a bad options value | merged into | `collections/ReactiveListTest` |
| keeps a name and compares elements with a custom equals | ported | `collections/ReactiveListTest` |
| does not subscribe or notify while it is constructed | ported | `collections/ReactiveListTest` |
| inserts at the start, middle, and end | merged into | `collections/ReactiveListTest` |
| rejects an insert outside 0..count and leaves the list | merged into | `collections/ReactiveListTest` |
| removes the first match and reports a miss | merged into | `collections/ReactiveListTest` |
| removes by index and rejects an index outside the list | merged into | `collections/ReactiveListTest` |
| replaces an element, keeps an equal write, and rejects a bad index | merged into | `collections/ReactiveListTest` |
| treats NaN as equal and -0 as distinct from 0 | merged into | `collections/ReactiveListTest` |
| walks a snapshot, so a write during iteration does not change the walk | ported | `collections/ReactiveListTest` |
| reruns count and value readers when the picture changes, not on an equal write | merged into | `collections/ReactiveListTest` |
| follows indexes across an insert and leaves earlier positions alone | merged into | `collections/ReactiveListTest` |
| follows indexes across a removal, including a position that becomes absent | ported | `collections/ReactiveListTest` |
| skips a shifted position whose value is still equal | ported | `collections/ReactiveListTest` |
| notifies only the replaced position, and presence only when a count crosses | merged into | `collections/ReactiveListTest` |
| runs a past-end read when a later write makes that position present | ported | `collections/ReactiveListTest` |
| subscribes a past-end read that the reaction does not catch | merged into | `collections/ReactiveListTest` |
| does not subscribe a negative index | merged into | `collections/ReactiveListTest` |
| tracks presence across copies, replacement, and clear | merged into | `collections/ReactiveListTest` |
| clear notifies the whole list, occupied positions, and values that were present | ported | `collections/ReactiveListTest` |
| does nothing when clear is called on an empty list | merged into | `collections/ReactiveListTest` |
| reads the whole list from indexOf, including when that index does not move | ported | `collections/ReactiveListTest` |
| enumeration subscribes to the whole list, even when the walk is empty or stops early | merged into | `collections/ReactiveListTest` |
| does not subscribe when code reads a picture | ported | `collections/ReactiveListTest` |
| coalesces several writes into one scheduled run and does not run them inline | merged into | `collections/ReactiveListTest` |
| a reaction that writes without reading is not scheduled again | ported | `collections/ReactiveListTest` |
| sees the final picture when a run writes several times | merged into | `collections/ReactiveListTest` |
| does not subscribe a read made while recording is paused | merged into | `collections/ReactiveListTest` |
| does not run a disposed reaction, including one already queued | merged into | `collections/ReactiveListTest` |
| does not run reactions after the reactor is disposed | ported | `collections/ReactiveListTest` |
| keeps an old picture intact after later writes | merged into | `collections/ReactiveListTest` |
| reuses the picture when a write is equal | merged into | `collections/ReactiveListTest` |
| diffs updated, added, and removed entries in index order | ported | `collections/ReactiveListTest` |
| shows a middle insert as updates at the shifted indexes and an add at the tail | merged into | `collections/ReactiveListTest` |
| treats a null previous as empty and rejects a foreign value | merged into | `collections/ReactiveListTest` |
| distinguishes null and undefined, including presence | deliberate difference | Java has no `undefined`; `null` is the only null value |
| removes only the first of several equal elements | ported | `collections/ReactiveListTest` |
| rejects negative and non-integer indexes without publishing | merged into | `collections/ReactiveListTest` |
| refuses whole-list assignment | merged into | `collections/ReactiveListTest` |
| lets a throwing equals reach the writer and store nothing | merged into | `collections/ReactiveListTest` |

## reactiveMultiDictionary.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| starts empty or from pairs and does not need a scheduler | merged into | `collections/ReactiveMultiDictionaryTest` |
| copies an iterable and keeps later edits of the source off the multi-dictionary | merged into | `collections/ReactiveMultiDictionaryTest` |
| rejects null, a non-iterable, a bad pair, a null key, and bad options | merged into | `collections/ReactiveMultiDictionaryTest` |
| keeps a name, the first instances, and compares with keyEquals and valueEquals | ported | `collections/ReactiveMultiDictionaryTest` |
| orders keys and values with compare and does not consult equals | ported | `collections/ReactiveMultiDictionaryTest` |
| does not subscribe or notify while it is constructed | merged into | `collections/ReactiveMultiDictionaryTest` |
| adds, removes, and clears pairs and keeps insertion order | merged into | `collections/ReactiveMultiDictionaryTest` |
| distinguishes a missing key, a stored undefined, and null | deliberate difference | Java has no `undefined`; `null` is supported as a key or value |
| treats NaN as one value and -0 as distinct from 0 | merged into | `collections/ReactiveMultiDictionaryTest` |
| keeps the stored key and value when set sees an equal pair | merged into | `collections/ReactiveMultiDictionaryTest` |
| appends new keys and leaves survivors in insertion order | merged into | `collections/ReactiveMultiDictionaryTest` |
| replaces the pairs in one write and leaves them unchanged when apply is rejected | ported | `collections/ReactiveMultiDictionaryTest` |
| runs removed before added, and an instance swap is not aligned back | ported | `collections/ReactiveMultiDictionaryTest` |
| walks a snapshot, so a write during iteration does not change the walk | merged into | `collections/ReactiveMultiDictionaryTest` |
| refuses whole-collection assignment through value, setValue, and exchange | ported | `collections/ReactiveMultiDictionaryTest` |
| lets a throwing comparer reach the writer and store nothing | merged into | `collections/ReactiveMultiDictionaryTest` |
| reruns whole-collection readers when the picture changes, not on an equal write | merged into | `collections/ReactiveMultiDictionaryTest` |
| splits key presence from the group, and leaves another key alone | ported | `collections/ReactiveMultiDictionaryTest` |
| subscribes a missing key and runs again when any value appears under it | merged into | `collections/ReactiveMultiDictionaryTest` |
| clear notifies keys that were present and leaves an absent key alone | merged into | `collections/ReactiveMultiDictionaryTest` |
| notifies presence only for keys the net change adds or removes | merged into | `collections/ReactiveMultiDictionaryTest` |
| a group read reruns when a different value under that key changes | merged into | `collections/ReactiveMultiDictionaryTest` |
| enumeration and keys subscribe to the whole multi-dictionary | merged into | `collections/ReactiveMultiDictionaryTest` |
| does not subscribe when code reads a picture or the sort flags | merged into | `collections/ReactiveMultiDictionaryTest` |
| coalesces several writes into one scheduled run and does not run them inline | merged into | `collections/ReactiveMultiDictionaryTest` |
| a reaction that writes without reading is not scheduled again | merged into | `collections/ReactiveMultiDictionaryTest` |
| sees the final picture when a run writes several times | merged into | `collections/ReactiveMultiDictionaryTest` |
| does not subscribe a read made while recording is paused | merged into | `collections/ReactiveMultiDictionaryTest` |
| does not run a disposed reaction, including one already queued | merged into | `collections/ReactiveMultiDictionaryTest` |
| does not run reactions after the reactor is disposed | merged into | `collections/ReactiveMultiDictionaryTest` |
| keeps an old picture intact after later writes | merged into | `collections/ReactiveMultiDictionaryTest` |
| reuses the empty picture after the last pair leaves | ported | `collections/ReactiveMultiDictionaryTest` |
| diffs unsorted pairs as removals then additions, in enumeration order | merged into | `collections/ReactiveMultiDictionaryTest` |
| diffs a sorted multi-dictionary in key order and value order | merged into | `collections/ReactiveMultiDictionaryTest` |
| treats a null previous as empty and rejects a picture from another multi-dictionary | ported | `collections/ReactiveMultiDictionaryTest` |

## reactiveQueue.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| starts empty or from an iterable and does not need a scheduler | merged into | `collections/ReactiveQueueTest` |
| copies an iterable, keeps duplicates, and ignores later edits of the source | ported | `collections/ReactiveQueueTest` |
| rejects null, a non-iterable, and a bad options value | merged into | `collections/ReactiveQueueTest` |
| has no picture and does not compare elements | deliberate difference | Java exposes an immutable `QueueVersion` snapshot with `diff` through `.value()`; see README Pictures |
| does not subscribe or notify while it is constructed | merged into | `collections/ReactiveQueueTest` |
| is first in, first out, and can add or take at either end | ported | `collections/ReactiveQueueTest` |
| distinguishes an empty pop from a stored undefined, null, NaN, or -0 | merged into | `collections/ReactiveQueueTest` |
| clears every element and leaves an empty queue alone | ported | `collections/ReactiveQueueTest` |
| takes each element once from either end | merged into | `collections/ReactiveQueueTest` |
| wakes the head only when that end changes, and the tail and count on their own | ported | `collections/ReactiveQueueTest` |
| takes buffered items one per run and runs once more when the pop finds the queue empty | ported | `collections/ReactiveQueueTest` |
| follows the same run counts at the tail | merged into | `collections/ReactiveQueueTest` |
| drains a queue in one run and follows up once | ported | `collections/ReactiveQueueTest` |
| wakes a waiting reader at either end when an element is added to an empty queue | merged into | `collections/ReactiveQueueTest` |
| subscribes count, including while the queue is empty, and again on every size change | ported | `collections/ReactiveQueueTest` |
| subscribes an empty pop that throws, then delivers the next push | ported | `collections/ReactiveQueueTest` |
| still schedules a follow-up when the same run pushes and then pops | ported | `collections/ReactiveQueueTest` |
| drops the head watch when a later run does not pop | ported | `collections/ReactiveQueueTest` |
| a paused pop consumes the element and does not subscribe | ported | `collections/ReactiveQueueTest` |
| does not run a disposed reaction, including one already queued | merged into | `collections/ReactiveQueueTest` |
| does not run reactions after the reactor is disposed | merged into | `collections/ReactiveQueueTest` |
| writes record nothing, so a reaction that only writes is not scheduled again | merged into | `collections/ReactiveQueueTest` |
| sees the final count when a run changes the size several times | merged into | `collections/ReactiveQueueTest` |
| coalesces several writes into one scheduled run and does not run them inline | merged into | `collections/ReactiveQueueTest` |
| lets an outside pop take the element a waiting reaction would have taken | merged into | `collections/ReactiveQueueTest` |
| shares items between reactions so each element is taken once | ported | `collections/ReactiveQueueTest` |

## reactiveSet.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| starts empty or from an iterable and does not need a scheduler | merged into | `collections/ReactiveSetTest` |
| keeps the first instance, copies the iterable, and accepts an options object | ported | `collections/ReactiveSetTest` |
| rejects null, a non-iterable, and a bad options value | merged into | `collections/ReactiveSetTest` |
| orders a sorted set with compare and does not consult equals | deliberate difference | Java uses `ReactiveSortedSet` for sorted ordering rather than a `compare` option on `ReactiveSet` |
| does not subscribe or notify while it is constructed | merged into | `collections/ReactiveSetTest` |
| adds, removes, and clears, and keeps insertion order | merged into | `collections/ReactiveSetTest` |
| keeps the stored instance when the element is added or set again | merged into | `collections/ReactiveSetTest` |
| treats NaN as one element and -0 as distinct from 0 | merged into | `collections/ReactiveSetTest` |
| distinguishes null and undefined | deliberate difference | Java has no `undefined`; `null` is supported as an element |
| replaces the whole set in one write and leaves it unchanged when apply is rejected | ported | `collections/ReactiveSetTest` |
| runs removed, then added, then updated, and publishes one picture | merged into | `collections/ReactiveSetTest` |
| walks a snapshot, so a write during iteration does not change the walk | merged into | `collections/ReactiveSetTest` |
| refuses whole-set assignment through value, setValue, and exchange | ported | `collections/ReactiveSetTest` |
| lets a throwing equals or compare reach the writer and store nothing | ported | `collections/ReactiveSetTest` |
| reruns whole-set readers when the picture changes, not on an equal write | merged into | `collections/ReactiveSetTest` |
| notifies presence only for the element that was added or removed | merged into | `collections/ReactiveSetTest` |
| clear notifies elements that were present and leaves an absent element alone | merged into | `collections/ReactiveSetTest` |
| an instance update notifies the whole set and not presence | ported | `collections/ReactiveSetTest` |
| set notifies presence only for elements the membership change added or removed | merged into | `collections/ReactiveSetTest` |
| enumeration subscribes to the whole set, even when the walk is empty or stops early | merged into | `collections/ReactiveSetTest` |
| does not subscribe when code reads a picture | ported | `collections/ReactiveSetTest` |
| coalesces several writes into one scheduled run and does not run them inline | merged into | `collections/ReactiveSetTest` |
| a reaction that writes without reading is not scheduled again | merged into | `collections/ReactiveSetTest` |
| sees the final picture when a run writes several times | merged into | `collections/ReactiveSetTest` |
| does not subscribe a read made while recording is paused | merged into | `collections/ReactiveSetTest` |
| does not run a disposed reaction, including one already queued | merged into | `collections/ReactiveSetTest` |
| does not run reactions after the reactor is disposed | merged into | `collections/ReactiveSetTest` |
| keeps an old picture intact after later writes | merged into | `collections/ReactiveSetTest` |
| reuses the empty picture and the current picture when nothing changes | merged into | `collections/ReactiveSetTest` |
| diffs unsorted changes as removals and updates, then additions | merged into | `collections/ReactiveSetTest` |
| diffs a sorted set in compare order | deliberate difference | Java uses `ReactiveSortedSet` for sorted ordering rather than a `compare` option on `ReactiveSet` |
| treats a null previous as empty and rejects a picture from another set | ported | `collections/ReactiveSetTest` |

## reactiveSortedDictionary.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| constructs empty or from entries, keeping first value and sorting by key | merged into | `collections/ReactiveSortedDictionaryTest` & `BlockTreeTest` |
| rejects null keys and accepts null/undefined values | deliberate difference | Java has no `undefined`; `BlockTree.defaultCompare` orders `null` keys first and accepts `null` values |
| keeps stored key instance on value update and propagates throwing valueEquals | merged into | `collections/ReactiveSortedDictionaryTest` & `BlockTreeTest` |
| diffs in comparer order, shares blocks, and rejects cross-owner diff | ported | `collections/ReactiveSortedDictionaryTest` & `BlockTreeTest` |
| supports atomic apply and exchange | ported | `collections/ReactiveSortedDictionaryTest` & `BlockTreeTest` |
| matches a reference Map across 400 randomized edits | merged into | `collections/ReactiveSortedDictionaryTest` & `BlockTreeTest` |
| subscribes granularly to presence vs value and subscribes before get throws | merged into | `collections/ReactiveSortedDictionaryTest` & `BlockTreeTest` |
| exposes Version static property | merged into | `collections/ReactiveSortedDictionaryTest` & `BlockTreeTest` |

## reactiveSortedSet.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| constructs empty or from items, keeping first instance and sorting in order | merged into | `collections/ReactiveSortedSetTest` & `BlockTreeTest` |
| rejects null or non-iterable items and invalid options | merged into | `collections/ReactiveSortedSetTest` & `BlockTreeTest` |
| sorts null first with default compare | merged into | `collections/ReactiveSortedSetTest` & `BlockTreeTest` |
| supports descending comparer for enumeration and diff | ported | `collections/ReactiveSortedSetTest` & `BlockTreeTest` |
| keeps held pictures immutable and shares untouched blocks across edits | ported | `collections/ReactiveSortedSetTest` & `BlockTreeTest` |
| throws ReactiveException when diffing pictures from different sets | ported | `collections/ReactiveSortedSetTest` & `BlockTreeTest` |
| supports clear, set (keeping stored instances), and atomic apply | merged into | `collections/ReactiveSortedSetTest` & `BlockTreeTest` |
| builds, sorts, and empties cleanly for every size 0..60 | merged into | `collections/ReactiveSortedSetTest` & `BlockTreeTest` |
| matches a reference Set across 400 randomized edits | ported | `collections/ReactiveSortedSetTest` & `BlockTreeTest` |
| triggers whole-set and per-element presence reactions accurately | ported | `collections/ReactiveSortedSetTest` & `BlockTreeTest` |
| exposes Version static property | merged into | `collections/ReactiveSortedSetTest` & `BlockTreeTest` |

## register.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| stores the initial value and does not trigger | merged into | `RegisterTest` |
| uses undefined when no initial value is given | deliberate difference | Java has no `undefined`; `new Register<>()` initializes to `null` |
| keeps its name | merged into | `RegisterTest` |
| uses Object.is, so NaN matches and -0 does not match 0 | merged into | `RegisterTest` |
| uses a custom equals function | merged into | `RegisterTest` |
| lets a throwing equals reach the writer and stores nothing | merged into | `RegisterTest` |
| rejects an equals option that is not a function | merged into | `RegisterTest` |
| setValue reports whether the value changed and exchange does not subscribe | merged into | `RegisterTest` |
| subscribes on read and reruns readers when the value changes | merged into | `RegisterTest` |
| reruns readers when triggered and ignores a paused read | merged into | `RegisterTest` |

## scheduler.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| uses the current scheduler, then the default, and throws when both are missing | merged into | `SchedulerTest` |
| rejects an empty name and runs work passed to run | ported | `SchedulerTest` |
| refuses run while another scheduler is current | ported | `SchedulerTest` |
| runs due reactions queued before the turn together on the first microtask | merged into | `SchedulerTest` |
| does not run queued work after shutdown, and a second shutdown does nothing | ported | `SchedulerTest` |
| lets the running reaction finish and be the last work | ported | `SchedulerTest` |
| shuts every scheduler down and does not wait for the current one | ported | `SchedulerTest` |
| warns when no handler is attached and when a handler throws | ported | `SchedulerTest` |
| runs a reaction on a microtask and a delay on a timer | merged into | `SchedulerTest` |
| does not move time until advance is called | ported | `SchedulerTest` |
| drains twenty due actions in one scheduled turn | ported | `SchedulerTest` |
| yields with setTimeout(0) when the item budget is used up, then resumes | merged into | `SchedulerTest` |
| yields when the time budget is used up, then resumes | ported | `SchedulerTest` |
| stops the batch when shutdown is called inside an item | ported | `SchedulerTest` |
| lets a reaction that retriggers itself yield, so shutdown can finish | ported | `SchedulerTest` |
| rejects a negative batch budget | ported | `SchedulerTest` |

## semantics.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| updates a computed register only when the result changes | merged into | `SemanticsTest` |
| disposes a replaced computed value after the write | merged into | `SemanticsTest` |
| leaves the computed register unchanged when the function throws | ported | `SemanticsTest` |
| records nothing when the same function is called outside a reaction | merged into | `SemanticsTest` |
| queues a reaction created by another reaction | ported | `SemanticsTest` |
| attributes a read inside equals to the running reaction | ported | `SemanticsTest` |
| queues every reader without changing the value | merged into | `SemanticsTest` |
| does not subscribe during a trigger | ported | `SemanticsTest` |

## timing.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| runs a delayed trigger at the earliest requested time | merged into | `TimingTest` |
| moves a future start to now when an ordinary trigger or a write arrives | ported | `TimingTest` |
| holds a queued reaction until the later suspension | ported | `TimingTest` |
| does not run a reaction that is only suspended | ported | `TimingTest` |
| lets a run schedule its own next time, and a hold remembers a trigger | merged into | `TimingTest` |
| runs at the later of a future start and a suspension | ported | `TimingTest` |
| clears a suspension when the reaction is disposed | ported | `TimingTest` |
| waits to run a delayed action and drops it when shutdown begins | ported | `TimingTest` |
| rejects a negative delay | ported | `TimingTest` |

## unwrap.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| reads and writes a plain register property as its value | deliberate difference | Java has no dynamic field proxies; use `Register<T>.value()` directly (see README) |
| subscribes a reaction on read and reruns it on write | deliberate difference | Java has no dynamic field proxies; use `Register<T>.value()` directly (see README) |
| does not subscribe a write, and leaves plain fields alone | deliberate difference | Java has no dynamic field proxies; use `Register<T>.value()` directly (see README) |
| stores a register assigned to a new property and unwraps it afterwards | deliberate difference | Java has no dynamic field proxies; use `Register<T>.value()` directly (see README) |
| keeps a ReactiveList property as the list | deliberate difference | Java has no dynamic field proxies; use `Register<T>.value()` directly (see README) |
| throws a TypeError for null, undefined, and primitives | deliberate difference | Java has no dynamic field proxies; use `Register<T>.value()` directly (see README) |
| stores registers assigned after super() and unwraps them on read | deliberate difference | Java has no dynamic field proxies; use `Register<T>.value()` directly (see README) |
| reads and writes through methods, and keeps instanceof | deliberate difference | Java has no dynamic field proxies; use `Register<T>.value()` directly (see README) |
| subscribes reactions to reads through the object and methods | deliberate difference | Java has no dynamic field proxies; use `Register<T>.value()` directly (see README) |
| keeps a ReactiveList field as the list | deliberate difference | Java has no dynamic field proxies; use `Register<T>.value()` directly (see README) |
| works for a bare ReactiveObject | deliberate difference | Java has no dynamic field proxies; use `Register<T>.value()` directly (see README) |

## when.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| runs the action once when the predicate is already true, but not inline | ported | `WhenTest` |
| waits until a later write makes the predicate true | merged into | `WhenTest` |
| checks a predicate over several registers and ignores changes that leave it false | ported | `WhenTest` |
| does not subscribe to a register the predicate stopped reading | ported | `WhenTest` |
| fires only once and drops its reaction, so later writes do not check again | merged into | `WhenTest` |
| does not run again when the action writes a register the predicate read | ported | `WhenTest` |
| runs the action paused, so registers it reads do not become dependencies | merged into | `WhenTest` |
| treats a truthy predicate result as true | merged into | `WhenTest` |
| accepts a null action and still discards the waiting reaction | ported | `WhenTest` |
| is cancelled by disposing the reactor before the condition holds | merged into | `WhenTest` |
| is cancelled by clearing the reactor, and by disposal before the first check | merged into | `WhenTest` |
| creates nothing on a disposed reactor | ported | `WhenTest` |
| reports an exception from the predicate and keeps waiting | ported | `WhenTest` |
| reports an exception from the action, which has already been discarded | ported | `WhenTest` |
| runs on the reactor's explicit scheduler, not on another one | merged into | `WhenTest` |
| uses the default scheduler when the reactor is created without one | merged into | `WhenTest` |
| uses the ambient scheduler when the reactor is created during its turn | ported | `WhenTest` |

## Summary

- **Total JS cases accounted for:** 332 / 332
- **Ported / covered:** 127
- **Merged into combined behaviour tests:** 182
- **Deliberate Java differences:** 23 (11 `unwrap` proxy cases + 12 JS-only `undefined`/promise/sorted-option cases)
