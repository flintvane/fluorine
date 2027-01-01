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

```java
import org.fluorine.*;

public class QuickStart {
    public static void main(String[] args) {
        Scheduler scheduler = new Scheduler("main");
        Register<String> first = new Register<>("Ada");
        Register<String> last = new Register<>("Lovelace");

        try (Reactor reactor = new Reactor(scheduler)) {
            reactor.add("greet", () ->
                System.out.println("Hello, " + first.value() + " " + last.value() + "!")
            );

            scheduler.run(() -> {}); // wait for initial run
            last.setValue("Byron");
            scheduler.run(() -> {});
        } finally {
            scheduler.shutdown();
            scheduler.waitFinished();
        }
    }
}
```

## Pausing, Delays, and Disposal

```java
// Reentrant try-with-resources pause: reads inside do not subscribe
try (PauseScope ignored = Reaction.pause()) {
    int snapshot = otherRegister.value();
}

// Or functional pause overloads:
int snapshot = Reaction.pause(otherRegister::value);
Reaction.pause(() -> log.add(otherRegister.value()));

// Timed runs (milliseconds or java.time.Duration):
Reaction r = reactor.add(() -> refresh());
Reaction.runAfter(Duration.ofMillis(200)); // inside the running reaction
Reaction.runNotBefore(Duration.ofMillis(50)); // throttle, inside the running reaction
r.suspend(100);                        // hold + trigger at t+100ms

// Disposal drops subscriptions immediately and cancels any queued run:
r.dispose();
```

## Derived Values and `when`

```java
Register<Integer> width = new Register<>(10);
Register<Integer> height = new Register<>(5);
Register<Integer> area = new Register<>(0);

reactor.computed(area, () -> width.value() * height.value());

// Wait once for a condition (first check is queued; disposes before running action paused):
reactor.when(() -> area.value() >= 100, () -> System.out.println("Large area!"));
```

## Reactive Collections

All ten reactive collections live in `org.fluorine.collections` and extend `Register<Version>`:

- `ReactiveList<T>` (fine-grained index, count, element presence)
- `ReactiveArray<T>` (fixed-length per-index)
- `ReactiveQueue<T>` (FIFO head, count, presence)
- `ReactiveSet<T>` (per-element, count)
- `ReactiveDictionary<K, V>` (per-key, count)
- `ReactiveSortedSet<T>` & `ReactiveSortedDictionary<K, V>` (persistent B+ tree `BlockTree`)
- `ReactiveHashedSet<T>` & `ReactiveHashedDictionary<K, V>` (persistent 32-way HAMT `HashTrie`)
- `ReactiveMultiDictionary<K, V>` (key -> distinct value set; empty groups auto-removed)

Every collection exposes an immutable snapshot through `.value()` with `.diff(previous)` returning `ChangeKind` (`ADDED`, `REMOVED`, `UPDATED`). Reading a snapshot records no dependencies.

## Errors and Deterministic Testing with `FakeClock`

User exceptions inside reactions and queued actions are routed to `Reactive.setUnhandledException(...)` (or logged via `java.util.logging`) rather than crashing the scheduler. Misuse of Fluorine itself throws `ReactiveException` directly to the caller.

```java
FakeClock clock = new FakeClock();
Scheduler scheduler = new Scheduler("test", clock);
Reactor reactor = new Reactor(scheduler);
Register<Integer> count = new Register<>(0);
List<Integer> seen = new ArrayList<>();

reactor.add(() -> seen.add(count.value()));
clock.drain();          // runs initial reaction deterministically (no thread)
count.setValue(42);
clock.drain();          // runs update immediately
clock.advance(100);     // advances virtual time by 100 ms
```

## Exported API

| Package | Class | Purpose |
|---|---|---|
| `org.fluorine` | `Scheduler` | Thread-per-scheduler (or `FakeClock`-driven) execution queue with 64-item / 8 ms batching |
| `org.fluorine` | `ExecutorScheduler` | Runs turns on a caller-supplied single-threaded `Executor` (e.g. Swing EDT) |
| `org.fluorine` | `Clock`, `RealClock`, `FakeClock` | Monotonic millisecond clocks for production and deterministic tests |
| `org.fluorine` | `Signal` | Reactive signal with no stored value (`recordRead`, `triggerReactions`) |
| `org.fluorine` | `Register<T>` | Reactive cell with `value()`, `setValue(T)`, `exchange(T)`, custom `BiPredicate` |
| `org.fluorine` | `Reaction` | Unit of reactive work; `pause`, `trigger`, `runAfter`, `runNotBefore`, `suspend`, `dispose` |
| `org.fluorine` | `PauseScope` | Reentrant `AutoCloseable` handle returned by `Reaction.pause()` |
| `org.fluorine` | `Reactor` | Lifetime scope owning reactions; `add`, `computed`, `when`, `clear`, `dispose`, weak `keepAlive=false` |
| `org.fluorine` | `Reactive` | Global `setUnhandledException`, `report`, `shutdown` |
| `org.fluorine` | `ReactiveException` | Unchecked exception for Fluorine API misuse |
| `org.fluorine.collections` | `ReactiveList<T>`, `ReactiveArray<T>`, `ReactiveQueue<T>` | Indexed and FIFO reactive collections with immutable versions & `diff` |
| `org.fluorine.collections` | `ReactiveSet<T>`, `ReactiveDictionary<K, V>` | Unordered reactive set and dictionary |
| `org.fluorine.collections` | `ReactiveSortedSet<T>`, `ReactiveSortedDictionary<K, V>` | Persistent `BlockTree` (B+ tree) sorted collections |
| `org.fluorine.collections` | `ReactiveHashedSet<T>`, `ReactiveHashedDictionary<K, V>` | Persistent `HashTrie` (32-way HAMT) hashed collections |
| `org.fluorine.collections` | `ReactiveMultiDictionary<K, V>` | Key-to-value-set reactive multi-dictionary |
| `org.fluorine.collections` | `ChangeKind`, `CollectionChanges`, `BlockTree`, `HashTrie` | Diff enums, immutable change records, and persistent data structures |

## Differences from the C# library

- **Time unit:** delays and clock timestamps are monotonic `double` milliseconds (with `java.time.Duration` overloads on every timed method) rather than .NET `TimeSpan`.
- **Equality:** defaults to `Objects.equals(a, b)`. In Java, `Double.valueOf(Double.NaN).equals(Double.valueOf(Double.NaN))` is `true` and `Double.valueOf(-0.0).equals(Double.valueOf(0.0))` is `false`, so writing `NaN` over `NaN` does not spuriously retrigger reactions. Pass a `BiPredicate<T, T>` for custom equality.
- **Ambient state:** `Scheduler.current()`, `Reaction.current()`, and `Reaction.isRecording()` are stored in `ThreadLocal`, isolated per thread.
- **Schedulers:** `Scheduler` owns one dedicated daemon thread by default (matching C# `ThreadScheduler`, with blocking `run()` and batched turns of up to 64 items / 8 ms). Passing a `FakeClock` runs synchronously on that clock without spawning a thread. `ExecutorScheduler` dispatches turns onto any caller-supplied single-threaded `Executor` (such as `Executors.newSingleThreadExecutor()` or `SwingUtilities::invokeLater`). There is no C# `PooledScheduler`, WPF, WinForms, or Blazor scheduler.
- **Weak reactors (`keepAlive = false`):** implemented with `WeakReference` and a `ReferenceQueue`. Garbage collection is best-effort and JVM-dependent; tests verify reachability using `System.gc()` with polling.
- **No `.value` wrapper / source generator:** Java does not support dynamic field proxies or C#-style partial property source generation without annotation processors, so reactive state is read explicitly via `register.value()`.
- **No `undefined` / async promises:** Java has no `undefined` (only `null`), and reactions take `Runnable` (`void`) rather than returning a Promise/Task. Any work launched on another thread or `CompletableFuture` after a reaction returns is outside the recording scope.
- **Disposal & pause:** disposing a reaction drops its subscriptions immediately and skips any already-queued run. A `PauseScope` belongs strictly to the reaction run that created it; closing it twice or after its run ends is a no-op.
- **Pictures & collections:** all ten collections expose immutable snapshot versions via `.value()` with `.diff(previous)`, including `ReactiveQueue.QueueVersion`. Sorted ordering is provided by `ReactiveSortedSet` and `ReactiveSortedDictionary` (backed by `BlockTree`), and hashed structural sharing by `ReactiveHashedSet` and `ReactiveHashedDictionary` (backed by `HashTrie`).
- **Timed runs:** `Reaction.runAfter` and `Reaction.runNotBefore` are static and act on the currently running reaction. Outside a reaction they do nothing. `reaction.suspend(delay)` holds a reaction without queueing a run by itself. A negative or non-finite delay throws `ReactiveException`.
- **Recording scope:** a read records only while the run that started it is still active and only on the thread that started that run. A read on another thread, in a `CompletableFuture` started inside a reaction, or after the run has ended does not subscribe.
- **Collections:** `setValue` and `exchange` are refused on every reactive collection. `containsKey` on the dictionaries and the multi-dictionary subscribes to presence only. `size()` / `count` subscribes to the whole collection. After an insert or removal, a shifted list index is notified only when the value at that index changed. `computed` rejects a reactive collection up front.
- **Parity:** see [`JS-PARITY.md`](JS-PARITY.md) for the full 332-case mapping against the JavaScript test suite.
