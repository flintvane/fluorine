[← Errors and testing with FakeClock](errors-and-testing.md) · [Topics](../index.md)

# 6. Reactive collections

All ten reactive collections live in `org.fluorine.collections` and extend `ReactiveCollection<V>` (which extends `Register<V>`).

- **Fine-grained reads** (`get`, `contains`, `containsKey`, `peek`) only re-run a reaction when the specific index, element, key, or head it read actually changes.
- **Immutable snapshots (pictures):** calling `.value()` returns an immutable version object and subscribes the running reaction to any change in the collection. Reading fields or calling `diff(previous)` on the returned snapshot object records no dependencies.
- **Read-only register value:** calling `setValue` or `exchange` on a collection throws `ReactiveException`. `reactor.computed` also rejects a reactive collection up front.
- **Diffs:** `current.diff(previous)` returns a list of `CollectionChanges` records (`IndexChange`, `ElementChange`, `EntryChange`, or `MultiEntryChange`) tagged with `ChangeKind.ADDED`, `ChangeKind.REMOVED`, or `ChangeKind.UPDATED`.

## 1. `ReactiveList<T>`

`ReactiveList<T>` tracks per-index, per-element (`contains`), and whole-collection (`size`/`isEmpty`) reads. Reading an index `>= size()` subscribes to that index before throwing `IndexOutOfBoundsException`, so appending an item that fills it triggers the reaction. Reading a negative index throws without subscribing. After an insert or removal, a shifted index is notified only when the value at that index actually changed.

```java
jshell> import java.util.List;
jshell> import org.fluorine.*;
jshell> import org.fluorine.collections.*;
jshell> var scheduler = new Scheduler("main");
jshell> var reactor = new Reactor(scheduler);
jshell> var tasks = new ReactiveList<>(List.of("build", "test"));
jshell> var r1 = reactor.add(() -> System.out.println("First: " + tasks.get(0)));
First: build
jshell> var r2 = reactor.add(() -> System.out.println("Has deploy? " + tasks.contains("deploy")));
Has deploy? false
jshell> var before = tasks.value();
jshell> tasks.add("deploy");
Has deploy? true
jshell> tasks.set(0, "compile");
First: compile
jshell> for (var c : tasks.value().diff(before)) System.out.println(c);
IndexChange[kind=UPDATED, index=0, oldValue=build, newValue=compile]
IndexChange[kind=ADDED, index=2, oldValue=null, newValue=deploy]
jshell> scheduler.shutdown();
```

## 2. `ReactiveArray<T>`

`ReactiveArray<T>` has a fixed length with per-index subscriptions. Create it from a list or with `new ReactiveArray<>(length, fillValue)`; `new ReactiveArray<>(length)` creates only an empty array (length 0). Updating index `1` does not wake a reaction reading index `0`.

```java
jshell> import java.util.List;
jshell> import org.fluorine.*;
jshell> import org.fluorine.collections.*;
jshell> var scheduler = new Scheduler("main");
jshell> var reactor = new Reactor(scheduler);
jshell> var slots = new ReactiveArray<>(List.of("empty", "empty", "empty"));
jshell> var r = reactor.add(() -> System.out.println("Slot 0: " + slots.get(0)));
Slot 0: empty
jshell> var before = slots.value();
jshell> slots.set(1, "worker-B");
jshell> slots.set(0, "worker-A");
Slot 0: worker-A
jshell> for (var c : slots.value().diff(before)) System.out.println(c);
IndexChange[kind=UPDATED, index=0, oldValue=empty, newValue=worker-A]
IndexChange[kind=UPDATED, index=1, oldValue=empty, newValue=worker-B]
jshell> scheduler.shutdown();
```

## 3. `ReactiveQueue<T>`

`ReactiveQueue<T>` is a double-ended reactive queue with head (`peek`/`tryPeek`), tail (`peekBack`), count (`size`/`isEmpty`), and presence (`contains`) subscriptions. Appending to a non-empty queue does not wake a reaction watching `tryPeek()`.

```java
jshell> import org.fluorine.*;
jshell> import org.fluorine.collections.*;
jshell> var scheduler = new Scheduler("main");
jshell> var reactor = new Reactor(scheduler);
jshell> var jobs = new ReactiveQueue<String>();
jshell> var r = reactor.add(() -> System.out.println("Next job: " + jobs.tryPeek().orElse("(none)")));
Next job: (none)
jshell> var before = jobs.value();
jshell> jobs.enqueue("index");
Next job: index
jshell> jobs.enqueue("backup");
jshell> var first = jobs.dequeue();
Next job: backup
jshell> System.out.println("Dequeued: " + first);
Dequeued: index
jshell> for (var c : jobs.value().diff(before)) System.out.println(c);
IndexChange[kind=ADDED, index=0, oldValue=null, newValue=backup]
jshell> scheduler.shutdown();
```

## 4. `ReactiveSet<T>`

`ReactiveSet<T>` is an unordered reactive set with per-element `contains` subscriptions and batch `apply` support.

```java
jshell> import org.fluorine.*;
jshell> import org.fluorine.collections.*;
jshell> var scheduler = new Scheduler("main");
jshell> var reactor = new Reactor(scheduler);
jshell> var roles = new ReactiveSet<String>();
jshell> var r = reactor.add(() -> System.out.println("Admin? " + roles.contains("admin")));
Admin? false
jshell> var before = roles.value();
jshell> roles.add("editor");
jshell> roles.add("admin");
Admin? true
jshell> for (var c : roles.value().diff(before)) System.out.println(c);
ElementChange[kind=ADDED, element=editor]
ElementChange[kind=ADDED, element=admin]
jshell> scheduler.shutdown();
```

## 5. `ReactiveSortedSet<T>`

`ReactiveSortedSet<T>` is backed by a persistent B+ tree (`BlockTree`) with structural sharing, subtree-skipping `diff(previous)`, sorted iteration, and indexed lookup via `atIndex(i)`.

```java
jshell> import org.fluorine.*;
jshell> import org.fluorine.collections.*;
jshell> var scheduler = new Scheduler("main");
jshell> var reactor = new Reactor(scheduler);
jshell> var tags = new ReactiveSortedSet<String>();
jshell> var r = reactor.add(() -> System.out.println("Has java? " + tags.contains("java")));
Has java? false
jshell> var before = tags.value();
jshell> tags.add("zeta");
jshell> tags.add("java");
Has java? true
jshell> tags.add("alpha");
jshell> System.out.println("Sorted: " + tags.value().items());
Sorted: [alpha, java, zeta]
jshell> for (var c : tags.value().diff(before)) System.out.println(c);
ElementChange[kind=ADDED, element=alpha]
ElementChange[kind=ADDED, element=java]
ElementChange[kind=ADDED, element=zeta]
jshell> scheduler.shutdown();
```

## 6. `ReactiveHashedSet<T>`

`ReactiveHashedSet<T>` is backed by a persistent 32-way hash trie (`HashTrie`) with structural sharing and subtree-skipping `diff(previous)`.

```java
jshell> import org.fluorine.*;
jshell> import org.fluorine.collections.*;
jshell> var scheduler = new Scheduler("main");
jshell> var reactor = new Reactor(scheduler);
jshell> var seen = new ReactiveHashedSet<String>();
jshell> var r = reactor.add(() -> System.out.println("Seen id-2? " + seen.contains("id-2")));
Seen id-2? false
jshell> var before = seen.value();
jshell> seen.add("id-1");
jshell> seen.add("id-2");
Seen id-2? true
jshell> seen.remove("id-1");
jshell> for (var c : seen.value().diff(before)) System.out.println(c);
ElementChange[kind=ADDED, element=id-2]
jshell> scheduler.shutdown();
```

## 7. `ReactiveDictionary<K, V>`

`ReactiveDictionary<K, V>` tracks per-key value reads (`get`, `tryGet`, `getOrDefault`) and presence-only reads (`containsKey`). Updating an existing key's value wakes value readers for that key, not `containsKey` readers or readers of other keys.

```java
jshell> import org.fluorine.*;
jshell> import org.fluorine.collections.*;
jshell> var scheduler = new Scheduler("main");
jshell> var reactor = new Reactor(scheduler);
jshell> var scores = new ReactiveDictionary<String, Integer>();
jshell> var r1 = reactor.add(() -> System.out.println("Alice: " + scores.getOrDefault("Alice", 0)));
Alice: 0
jshell> var r2 = reactor.add(() -> System.out.println("Has Alice? " + scores.containsKey("Alice")));
Has Alice? false
jshell> var before = scores.value();
jshell> scores.set("Bob", 10);
jshell> scores.set("Alice", 42);
Has Alice? true
Alice: 42
jshell> scores.set("Alice", 99);
Alice: 99
jshell> for (var c : scores.value().diff(before)) System.out.println(c);
EntryChange[kind=ADDED, key=Bob, oldValue=null, newValue=10]
EntryChange[kind=ADDED, key=Alice, oldValue=null, newValue=99]
jshell> scheduler.shutdown();
```

Notice that changing Alice's score from `42` to `99` woke the `getOrDefault` reaction but not the `containsKey` reaction.

## 8. `ReactiveSortedDictionary<K, V>`

`ReactiveSortedDictionary<K, V>` is backed by `BlockTree`. Keys are always in sorted order, snapshots support `atIndex(i)`, and `diff(previous)` skips unchanged subtrees.

```java
jshell> import org.fluorine.*;
jshell> import org.fluorine.collections.*;
jshell> var scheduler = new Scheduler("main");
jshell> var reactor = new Reactor(scheduler);
jshell> var board = new ReactiveSortedDictionary<String, Integer>();
jshell> var r = reactor.add(() -> System.out.println("Alice: " + board.getOrDefault("alice", 0)));
Alice: 0
jshell> var before = board.value();
jshell> board.set("charlie", 30);
jshell> board.set("alice", 50);
Alice: 50
jshell> board.set("bob", 40);
jshell> System.out.println("Sorted keys: " + board.value().keys());
Sorted keys: [alice, bob, charlie]
jshell> for (var c : board.value().diff(before)) System.out.println(c);
EntryChange[kind=ADDED, key=alice, oldValue=null, newValue=50]
EntryChange[kind=ADDED, key=bob, oldValue=null, newValue=40]
EntryChange[kind=ADDED, key=charlie, oldValue=null, newValue=30]
jshell> scheduler.shutdown();
```

## 9. `ReactiveHashedDictionary<K, V>`

`ReactiveHashedDictionary<K, V>` is backed by `HashTrie` for persistent hashed key-value storage with structural sharing and subtree-skipping `diff(previous)`.

```java
jshell> import org.fluorine.*;
jshell> import org.fluorine.collections.*;
jshell> var scheduler = new Scheduler("main");
jshell> var reactor = new Reactor(scheduler);
jshell> var config = new ReactiveHashedDictionary<String, String>();
jshell> var r = reactor.add(() -> System.out.println("theme=" + config.getOrDefault("theme", "light")));
theme=light
jshell> var before = config.value();
jshell> config.set("lang", "en");
jshell> config.set("theme", "dark");
theme=dark
jshell> config.remove("lang");
jshell> for (var c : config.value().diff(before)) System.out.println(c);
EntryChange[kind=ADDED, key=theme, oldValue=null, newValue=dark]
jshell> scheduler.shutdown();
```

## 10. `ReactiveMultiDictionary<K, V>`

`ReactiveMultiDictionary<K, V>` maps each key to a set of distinct values and removes empty key groups automatically. `containsKey(key)` subscribes to key presence only, `contains(key, value)` subscribes to a specific pair, and `getValues(key)` subscribes to that key's values.

```java
jshell> import org.fluorine.*;
jshell> import org.fluorine.collections.*;
jshell> var scheduler = new Scheduler("main");
jshell> var reactor = new Reactor(scheduler);
jshell> var tags = new ReactiveMultiDictionary<String, String>();
jshell> var r1 = reactor.add(() -> System.out.println("java tags: " + tags.getValues("java")));
java tags: []
jshell> var r2 = reactor.add(() -> System.out.println("has java? " + tags.containsKey("java")));
has java? false
jshell> var before = tags.value();
jshell> tags.add("java", "reactive");
has java? true
java tags: [reactive]
jshell> tags.add("java", "jvm");
java tags: [reactive, jvm]
jshell> for (var c : tags.value().diff(before)) System.out.println(c);
MultiEntryChange[kind=ADDED, key=java, value=reactive]
MultiEntryChange[kind=ADDED, key=java, value=jvm]
jshell> tags.remove("java", "reactive");
java tags: [jvm]
jshell> tags.remove("java", "jvm");
has java? false
java tags: []
jshell> scheduler.shutdown();
```

[← Errors and testing with FakeClock](errors-and-testing.md) · [Topics](../index.md)

## Null values and `Optional<T>`

All ten reactive collections reject null elements, keys and values with `NullPointerException`, as `List.of` and `Map.of` do. This includes initial contents and bulk operations: if any entry is null, the collection stays unchanged and no reaction is notified. Looking up a null key or element also throws `NullPointerException`. A plain `Register<T>` may still hold null.

`tryGet` on the dictionaries and `tryPeek`, `tryPopFront`, `tryPopBack` and `tryDequeue` on `ReactiveQueue` return a `java.util.Optional<T>`. `Optional.empty()` means the key is missing or the queue is empty.

```java
jshell> import org.fluorine.collections.*;
jshell> var ages = new ReactiveDictionary<String, Integer>();
jshell> ages.set("Ada", 36);
jshell> System.out.println(ages.tryGet("Ada").isPresent() + " " + ages.tryGet("Ada").orElseThrow());
true 36
jshell> System.out.println(ages.tryGet("nobody").isPresent());
false
jshell> try { ages.set("unknown", null); } catch (NullPointerException e) { System.out.println(e.getMessage()); }
Reactive collections do not allow null values.
```

## Comparing pictures with `diff`

On sets, dictionaries, the multi-dictionary and the sorted and hashed collections, `diff(previous)` requires a picture of the same collection and throws `ReactiveException` for a picture of another collection. Lists, arrays and queues compare by index, so they also accept a picture of another collection of the same kind. A `null` previous counts as empty.

