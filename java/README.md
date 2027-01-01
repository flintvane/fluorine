# Fluorine for Java

Zero-dependency Java 21 port of the [Fluorine](../) fine-grained reactive programming library.

Registers hold state; reactions record every register they read and re-run automatically when any of those values change.

## Requirements & Build

- **JDK 21 LTS** (or later)
- **Maven 3.9+** (zero runtime dependencies; JUnit 5 is test-only)

```bash
cd java
mvn test
```

## Quick Start

Interactive `jshell` session (`jshell --class-path java/target/classes`, omitting `$1 ==>` value echoes):

```java
jshell> import org.fluorine.*;
jshell> var scheduler = new Scheduler("main");
jshell> var first = new Register<>("Ada");
jshell> var last = new Register<>("Lovelace");
jshell> var reactor = new Reactor(scheduler);
jshell> var r = reactor.add("greet", () ->
   ...>     System.out.println("Hello, " + first.value() + " " + last.value() + "!")
   ...> );
Hello, Ada Lovelace!
jshell> last.setValue("Byron");
Hello, Ada Byron!
jshell> scheduler.shutdown();
```

## Pausing, Delays, and Disposal

```java
jshell> import java.time.Duration;
jshell> import org.fluorine.*;
jshell> var scheduler = new Scheduler("main");
jshell> var reactor = new Reactor(scheduler);
jshell> var primary = new Register<>(10);
jshell> var secondary = new Register<>(5);
jshell> var r = reactor.add(() -> {
   ...>     int a = primary.value();
   ...>     int b;
   ...>     try (PauseScope ignored = Reaction.pause()) {
   ...>         b = secondary.value(); // untracked read
   ...>     }
   ...>     System.out.println("a+b=" + (a + b));
   ...> });
a+b=15
jshell> secondary.setValue(20);
jshell> primary.setValue(30);
a+b=50
jshell> r.dispose();
jshell> primary.setValue(40);
jshell> scheduler.shutdown();
```

Inside a running reaction, call `Reaction.runAfter(Duration.ofMillis(200))` to schedule another run after a delay or `Reaction.runNotBefore(Duration.ofMillis(50))` to throttle re-runs. Outside a reaction, `r.trigger(delay)` schedules a delayed run and `r.suspend(delay)` holds `r` until `delay` from now without queueing a run by itself.

## Derived Values and `when`

```java
jshell> import org.fluorine.*;
jshell> var scheduler = new Scheduler("main");
jshell> var reactor = new Reactor(scheduler);
jshell> var width = new Register<>(10);
jshell> var height = new Register<>(5);
jshell> var area = new Register<>(0);
jshell> var c = reactor.computed(area, () -> width.value() * height.value());
jshell> reactor.when(() -> area.value() >= 100, () -> System.out.println("Large area: " + area.value()));
jshell> width.setValue(25);
Large area: 125
jshell> width.setValue(30);
jshell> scheduler.shutdown();
```

## Reactive Collections

All ten reactive collections live in `org.fluorine.collections` and extend `ReactiveCollection<V>` (`Register<V>`):

- `ReactiveList<T>` (fine-grained index, count, element presence)
- `ReactiveArray<T>` (fixed-length per-index)
- `ReactiveQueue<T>` (double-ended queue with head, tail, count, and presence)
- `ReactiveSet<T>` (per-element, count)
- `ReactiveDictionary<K, V>` (per-key, presence-only `containsKey`, count)
- `ReactiveSortedSet<T>` & `ReactiveSortedDictionary<K, V>` (persistent B+ tree `BlockTree`)
- `ReactiveHashedSet<T>` & `ReactiveHashedDictionary<K, V>` (persistent 32-way HAMT `HashTrie`)
- `ReactiveMultiDictionary<K, V>` (key -> distinct value set; empty groups auto-removed)

Collections reject null elements, keys and values with `NullPointerException`. Lookups that may find nothing return `Optional`.

Every collection exposes an immutable snapshot through `.value()` (which subscribes the active reaction to any change in the collection; reading from the returned snapshot object records no dependencies) with `.diff(previous)` returning `ChangeKind` (`ADDED`, `REMOVED`, `UPDATED`).

```java
jshell> import java.util.List;
jshell> import org.fluorine.*;
jshell> import org.fluorine.collections.*;
jshell> var scheduler = new Scheduler("main");
jshell> var reactor = new Reactor(scheduler);
jshell> var tasks = new ReactiveList<>(List.of("build", "test"));
jshell> var r = reactor.add(() -> System.out.println("Has deploy? " + tasks.contains("deploy")));
Has deploy? false
jshell> var before = tasks.value();
jshell> tasks.add("deploy");
Has deploy? true
jshell> System.out.println(tasks.value().diff(before));
[IndexChange[kind=ADDED, index=2, oldValue=null, newValue=deploy]]
jshell> scheduler.shutdown();
```

## Errors and Deterministic Testing with `FakeClock`

User exceptions inside reactions and queued actions are routed to `Reactive.setUnhandledException(...)` (or logged via `java.util.logging`) rather than crashing the scheduler. Misuse of Fluorine itself throws `ReactiveException` directly to the caller.

```java
import java.util.*;
import org.fluorine.*;

public class FakeClockQuickStart {
    public static void main(String[] args) {
        FakeClock clock = new FakeClock();
        Scheduler scheduler = new Scheduler("test", clock);
        Register<Integer> count = new Register<>(0);
        List<Integer> seen = new ArrayList<>();

        try (Reactor reactor = new Reactor(scheduler)) {
            reactor.add(() -> seen.add(count.value()));
            clock.drain();          // runs initial reaction deterministically (no thread)
            count.setValue(42);
            clock.drain();          // runs update immediately
            clock.advance(100);     // advances virtual time by 100 ms
        } finally {
            scheduler.shutdown();
        }
        System.out.println(seen);
    }
}
```

Output:

```text
[0, 42]
```

## Exported API

| Package | Class | Purpose |
|---|---|---|
| `org.fluorine` | `Scheduler` | Thread-per-scheduler (or `FakeClock`-driven) execution queue with 64-item / 8 ms batching |
| `org.fluorine` | `ExecutorScheduler` | Runs turns on a caller-supplied single-threaded `Executor` (e.g. Swing EDT) |
| `org.fluorine` | `Clock`, `RealClock`, `FakeClock` | Monotonic millisecond clocks for production and deterministic tests |
| `org.fluorine` | `Signal` | Reactive signal with no stored value (`recordRead`, `triggerReactions`) |
| `org.fluorine` | `Register<T>` | Reactive cell with `value()`, `getValue()`, `setValue(T)`, `exchange(T)`, custom `BiPredicate`; may hold null |
| `org.fluorine` | `Reaction` | Unit of reactive work; `pause`, `trigger`, `runAfter`, `runNotBefore`, `suspend`, `dispose` |
| `org.fluorine` | `PauseScope` | Reentrant `AutoCloseable` handle returned by `Reaction.pause()` |
| `org.fluorine` | `Reactor` | Lifetime scope owning reactions; `add`, `computed`, `when`, `clear`, `dispose`, weak `keepAlive=false` |
| `org.fluorine` | `Reactive` | Global `setUnhandledException`, `report`, `shutdown` |
| `org.fluorine` | `ReactiveException` | Unchecked exception for Fluorine API misuse |
| `org.fluorine.collections` | `ReactiveCollection<V>` | Base class of all ten reactive collections (read-only `setValue` / `exchange`; no null elements, keys or values) |
| `org.fluorine.collections` | `ReactiveList<T>`, `ReactiveArray<T>`, `ReactiveQueue<T>` | Indexed and double-ended reactive collections with immutable versions & `diff`; queue try-lookups return `Optional<T>` |
| `org.fluorine.collections` | `ReactiveSet<T>`, `ReactiveDictionary<K, V>` | Unordered reactive set and dictionary; `tryGet` returns `Optional<V>` |
| `org.fluorine.collections` | `ReactiveSortedSet<T>`, `ReactiveSortedDictionary<K, V>` | Persistent `BlockTree` (B+ tree) sorted collections; `tryGet` on the dictionary returns `Optional<V>` |
| `org.fluorine.collections` | `ReactiveHashedSet<T>`, `ReactiveHashedDictionary<K, V>` | Persistent `HashTrie` (32-way HAMT) hashed collections; `tryGet` on the dictionary returns `Optional<V>` |
| `org.fluorine.collections` | `ReactiveMultiDictionary<K, V>` | Key-to-value-set reactive multi-dictionary |
| `org.fluorine.collections` | `ChangeKind`, `CollectionChanges`, `BlockTree`, `HashTrie` | Diff enums, immutable change records, and persistent data structures |

## Differences from the C# library

- **Time unit:** delays and clock timestamps are monotonic `double` milliseconds (with `java.time.Duration` overloads on every timed method) rather than .NET `TimeSpan`.
- **Equality:** defaults to `Objects.equals(a, b)`. In Java, `Double.valueOf(Double.NaN).equals(Double.valueOf(Double.NaN))` is `true` and `Double.valueOf(-0.0).equals(Double.valueOf(0.0))` is `false`, so writing `NaN` over `NaN` does not spuriously retrigger reactions. Pass a `BiPredicate<T, T>` for custom equality.
- **Ambient state:** `Scheduler.current()`, `Reaction.current()`, and `Reaction.isRecording()` are stored in `ThreadLocal`, isolated per thread.
- **Schedulers:** `Scheduler` owns one dedicated daemon thread by default (matching C# `ThreadScheduler`, with blocking `run()` and batched turns of up to 64 items / 8 ms). Passing a `FakeClock` runs synchronously on that clock without spawning a thread. `ExecutorScheduler` dispatches turns onto any caller-supplied single-threaded `Executor` (such as `Executors.newSingleThreadExecutor()` or `SwingUtilities::invokeLater`). There is no C# `PooledScheduler`, WPF, WinForms, or Blazor scheduler.
- **Weak reactors (`keepAlive = false`):** implemented with `WeakReference` and a `ReferenceQueue`. As in C#, a weak reactor lives only through its owner and the registers its reactions read. A register or signal that a reaction has read holds that reaction, and the reaction holds its reactor, so a subscribed weak reactor stays alive as long as those registers are reachable, even after your own reference to the reactor is dropped. It can be collected, without being disposed, once nothing references it and the registers its reactions read are gone. Queued runs, immediate or timed, do not keep it alive. Garbage collection is best-effort and JVM-dependent.
- **No `.value` wrapper / source generator:** Java does not support dynamic field proxies or C#-style partial property source generation without annotation processors, so reactive state is read explicitly via `register.value()`.
- **No `undefined` / async promises:** Java has no `undefined` (only `null`), and reactions take `Runnable` (`void`) rather than returning a Promise/Task. Any work launched on another thread or `CompletableFuture` after a reaction returns is outside the recording scope.
- **Disposal & pause:** disposing a reaction drops its subscriptions immediately and skips any already-queued run. A `PauseScope` belongs strictly to the reaction run that created it; closing it twice or after its run ends is a no-op.
- **Pictures & collections:** all ten collections expose immutable snapshot versions via `.value()` with `.diff(previous)`, including `ReactiveQueue.QueueVersion`. Calling `.value()` subscribes to the whole collection, while reading from the returned snapshot records nothing. Sorted ordering is provided by `ReactiveSortedSet` and `ReactiveSortedDictionary` (backed by `BlockTree`), and hashed structural sharing by `ReactiveHashedSet` and `ReactiveHashedDictionary` (backed by `HashTrie`).
- **Timed runs:** `Reaction.runAfter` and `Reaction.runNotBefore` are static and act on the currently running reaction. Outside a reaction they do nothing. `reaction.suspend(delay)` suspends a reaction for `delay`: while suspended it does not run, whether or not it is queued, and it stays subscribed. Suspending does not queue a run; when the suspension ends, a queued reaction runs once and an unqueued one does not. A negative or non-finite delay throws `ReactiveException`.
- **Recording scope:** a read records only while the run that started it is still active and only on the thread that started that run. A read on another thread, in a `CompletableFuture` started inside a reaction, or after the run has ended does not subscribe.
- **Collections:** `setValue` and `exchange` are refused on every reactive collection. `containsKey` on the dictionaries and the multi-dictionary subscribes to presence only. `size()` / `keyCount()` / `totalCount()` subscribes to the whole collection on lists, sets, dictionaries, and multi-dictionaries, while `ReactiveQueue.size()` subscribes to count changes. After an insert or removal, a shifted list index is notified only when the value at that index changed. `computed` rejects a reactive collection up front.
- **Null in collections:** unlike C#, which allows null values and elements, all ten Java reactive collections reject null elements, keys and values with `NullPointerException`, as `List.of` and `Map.of` do. This applies to constructors, single writes, bulk operations and `apply`. The null is rejected before anything is recorded or changed; a bulk operation containing null leaves the collection unchanged and notifies nothing. Looking up or removing a null key or element also throws `NullPointerException`. A non-empty `ReactiveArray` needs a non-null fill value or an initial list; `new ReactiveArray<T>(length)` is only valid for length 0. A plain `Register<T>` may still hold null, and a whole collection still cannot be assigned.
- **Optional lookups:** `tryGet` on the dictionaries, and `tryPeek`, `tryPopFront`, `tryPopBack` and `tryDequeue` on `ReactiveQueue`, return `java.util.Optional<T>`. `Optional.empty()` means the key is missing or the queue is empty.
- **`diff(previous)`:** on sets, dictionaries, the multi-dictionary and the sorted and hashed collections, `previous` must be a picture of the same collection; a picture of another collection throws `ReactiveException`. Lists, arrays and queues compare by index, so they accept a picture of another collection of the same kind. A `null` previous counts as empty everywhere. Every `*Version` has a readable `toString()`.
- **Disposed reactors:** `reactor.queue(action)`, with or without a delay, does nothing on a disposed reactor.
- **Parity:** see [`JS-PARITY.md`](JS-PARITY.md) for the full 332-case mapping against the JavaScript test suite.
