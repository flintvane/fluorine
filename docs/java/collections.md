# Reactive collections (Java)

All ten reactive collections live in `org.fluorine.collections` and extend `Register<Version>`. Each exposes an immutable snapshot via `.value()` with `.diff(previous)`, plus fine-grained read methods that only re-run a reaction when the specific index, key, element, or count it read actually changes.

## Lists, arrays, and queues

```java
import java.util.List;
import org.fluorine.*;
import org.fluorine.collections.*;

FakeClock clock = new FakeClock();
Scheduler s = new Scheduler("col", clock);
Reactor rx = new Reactor(s);

ReactiveList<String> tasks = new ReactiveList<>(List.of("build", "test"));
rx.add(() -> System.out.println("First task: " + tasks.get(0)));
rx.add(() -> System.out.println("Has deploy? " + tasks.contains("deploy")));
clock.drain();

var before = tasks.value();
tasks.add("deploy");           // wakes contains("deploy"), NOT get(0)
clock.drain();

var changes = tasks.value().diff(before);
changes.forEach(c -> System.out.println(c.kind() + " @" + c.index() + " -> " + c.newValue()));
```

- **`ReactiveList<T>`**: reading a negative index throws without subscribing; reading an index `>= size()` subscribes to that index and then throws, so appending an item that fills it triggers the reaction.
- **`ReactiveArray<T>`**: fixed length with per-index subscriptions.
- **`ReactiveQueue<T>`**: FIFO queue with head (`peek`/`tryPeek`), `size()`, and `contains(item)` subscriptions.

## Sets and dictionaries

```java
ReactiveDictionary<String, Integer> scores = new ReactiveDictionary<>();
rx.add(() -> System.out.println("Alice: " + scores.getOrDefault("Alice", 0)));
clock.drain();

scores.set("Bob", 10);   // does NOT wake Alice's reaction
scores.set("Alice", 42); // wakes Alice's reaction
clock.drain();
```

## Persistent sorted and hashed collections

- **`ReactiveSortedSet<T>`** and **`ReactiveSortedDictionary<K, V>`** are backed by a persistent B+ tree (`BlockTree`) with structural sharing and subtree-skipping `diff(previous)`.
- **`ReactiveHashedSet<T>`** and **`ReactiveHashedDictionary<K, V>`** are backed by a persistent 32-way hash trie (`HashTrie`) with structural sharing and subtree-skipping `diff(previous)`.

```java
ReactiveSortedDictionary<String, Integer> leaderboard = new ReactiveSortedDictionary<>();
var v1 = leaderboard.value();
leaderboard.set("charlie", 30);
leaderboard.set("alice", 50);
leaderboard.set("bob", 40);
// Keys are always sorted: ["alice", "bob", "charlie"]
System.out.println(leaderboard.value().keys());
System.out.println("Diff count: " + leaderboard.value().diff(v1).size());
```

## Multi-dictionary

`ReactiveMultiDictionary<K, V>` maps each key to a set of distinct values and removes empty groups automatically:

```java
ReactiveMultiDictionary<String, String> tags = new ReactiveMultiDictionary<>();
tags.add("java", "reactive");
tags.add("java", "jvm");
System.out.println(tags.getValues("java")); // [reactive, jvm]
tags.remove("java", "reactive");
tags.remove("java", "jvm");
System.out.println(tags.containsKey("java")); // false
```
