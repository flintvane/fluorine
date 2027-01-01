# Schedulers, timed runs, and shutdown (Java)

## Thread-per-scheduler and batching

`new Scheduler("name")` starts one dedicated daemon thread. Due items run in earliest-due-first, FIFO-on-tie order, in batches of up to **64 items** or **8 ms** before yielding so a self-retriggering reaction cannot starve other work.

```java
import java.time.Duration;
import org.fluorine.*;

Scheduler scheduler = new Scheduler("worker");
try {
    // Synchronous cross-thread call: blocks until it runs on the scheduler's thread
    String threadName = scheduler.run(() -> Thread.currentThread().getName());
    System.out.println("Ran on: " + threadName);

    // Default scheduler fallback for new Reactor()
    Scheduler.setDefault(scheduler);
    Reactor reactor = new Reactor();
    reactor.queue(() -> System.out.println("Queued action"));
    scheduler.run(() -> {});
} finally {
    scheduler.shutdown();
    scheduler.waitFinished(Duration.ofSeconds(5));
}
```

## `ExecutorScheduler`

To run reactions on an existing single-threaded `Executor` (such as a custom thread pool or Swing's EDT via `SwingUtilities::invokeLater`), use `ExecutorScheduler`:

```java
import java.util.concurrent.*;
import org.fluorine.*;

ExecutorService single = Executors.newSingleThreadExecutor();
ExecutorScheduler scheduler = new ExecutorScheduler("ui", single);
try {
    scheduler.run(() -> System.out.println("Running on custom executor"));
} finally {
    scheduler.shutdown();
    scheduler.waitFinished();
    single.shutdown();
}
```

## Timed runs

Every timed method accepts either `double` milliseconds or `java.time.Duration`:

```java
FakeClock clock = new FakeClock();
Scheduler s = new Scheduler("timed", clock);
Reactor rx = new Reactor(s);

Reaction r = rx.add(() -> System.out.println("At " + clock.now() + " ms"));
clock.drain();

Reaction.runAfter(Duration.ofMillis(100)); // inside the running reaction, run at t = 100 ms
Reaction.runNotBefore(50);                 // inside the running reaction, hold triggers until t >= 50 ms
clock.advance(100);
```

## Global shutdown

`Reactive.shutdown()` requests shutdown on every live scheduler and waits for all other threaded schedulers to finish disposing their reactors.
