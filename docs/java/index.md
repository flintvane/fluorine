[Topics](../index.md) · [Registers and signals →](registers.md)

# 1. Fluorine for Java: overview and first reaction

Fluorine for Java is a zero-dependency Java 21 LTS port in the `java/` folder of this repository. It includes a thread-per-scheduler `Scheduler`, an `ExecutorScheduler` for existing single-threaded executors (such as Swing's EDT), weak reactors (`keepAlive = false`), `FakeClock` for deterministic tests, and all ten reactive collections.

State lives in registers. A reaction does not declare what it reads: every register it touches while running becomes a dependency, and a later change queues the reaction again. Dependencies are recorded fresh on every run.

## Building and running tests

Requirements: **JDK 21 LTS** (or later) and **Maven 3.9+**. JUnit 5 is test-only; the library itself has no runtime dependencies.

```bash
cd java
mvn test
```

## Your first reaction

These examples are shown as interactive `jshell` sessions (`jshell --class-path java/target/classes`), omitting `jshell`'s `$1 ==>` return-value echoes so the program output is easy to follow:

```java
jshell> import org.fluorine.*;
jshell> var scheduler = new Scheduler("app");
jshell> Scheduler.setDefault(scheduler);
jshell> var first = new Register<>("Ada");
jshell> var last = new Register<>("Lovelace");
jshell> var reactor = new Reactor();
jshell> var r = reactor.add("full-name", () ->
   ...>     System.out.println(first.value() + " " + last.value())
   ...> );
Ada Lovelace
jshell> last.setValue("Byron");
Ada Byron
jshell> scheduler.shutdown();
```

The scheduler runs reactions on its own daemon worker thread. In an interactive session, each prompt is a pause long enough for the worker thread to finish the queued reaction, so its output appears under the line that triggered it.

In a standalone program, `scheduler.run(() -> {})` blocks until every reaction already queued ahead of it has run. Call it again if a reaction writes to another register and queues a follow-up reaction. That barrier does not wait for delayed runs. Every program ends with `scheduler.shutdown()` and `scheduler.waitFinished()` to dispose live reactors and stop the worker thread.

When multiple writes happen before the reaction starts, they coalesce into a single run that sees all of the new values. Here `scheduler.run(...)` adds the reaction and updates both registers together on the worker thread, so the reaction runs once:

```java
jshell> import org.fluorine.*;
jshell> var scheduler = new Scheduler("app");
jshell> var first = new Register<>("Ada");
jshell> var last = new Register<>("Lovelace");
jshell> var reactor = new Reactor(scheduler);
jshell> scheduler.run(() -> {
   ...>     reactor.add(() -> System.out.println(first.value() + " " + last.value()));
   ...>     first.setValue("Augusta");
   ...>     last.setValue("King");
   ...> });
Augusta King
jshell> scheduler.shutdown();
```

## Threading model

- **Thread-per-scheduler by default.** Every `Scheduler` backed by `RealClock` owns one dedicated daemon thread, matching the C# `ThreadScheduler`. Reactions on that scheduler run one at a time in earliest-due-first, FIFO-on-tie order, so reaction bodies do not race with each other.
- **Bounded turns.** Due items drain in batches of up to 64 items or 8 ms before yielding, so a self-retriggering reaction cannot starve other work.
- **Thread-safe cross-thread writes.** Writing to a `Register<T>` from any thread is safe and wakes subscribed reactions on their own schedulers.
- **Thread-local ambient state.** `Scheduler.current()`, `Reaction.current()`, and `Reaction.isRecording()` live in `ThreadLocal` and stay isolated per thread.
- **Optional custom executor or virtual clock.** Use `ExecutorScheduler` to run turns on an existing single-threaded `Executor` (such as Swing's EDT), or pass a `FakeClock` to `Scheduler` in tests.

## What is exported

| Package | Classes |
| --- | --- |
| `org.fluorine` | `Scheduler`, `ExecutorScheduler`, `Clock`, `RealClock`, `FakeClock`, `Signal`, `Register<T>`, `Reaction`, `PauseScope`, `Reactor`, `Reactive`, `ReactiveException` |
| `org.fluorine.collections` | `ReactiveCollection<V>`, `ChangeKind`, `CollectionChanges`, `ReactiveList<T>`, `ReactiveArray<T>`, `ReactiveQueue<T>`, `ReactiveSet<T>`, `ReactiveSortedSet<T>`, `ReactiveHashedSet<T>`, `ReactiveDictionary<K, V>`, `ReactiveSortedDictionary<K, V>`, `ReactiveHashedDictionary<K, V>`, `ReactiveMultiDictionary<K, V>`, `BlockTree`, `HashTrie` |

[Topics](../index.md) · [Registers and signals →](registers.md)
