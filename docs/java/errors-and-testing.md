[← Schedulers, timed runs and shutdown](schedulers-and-timing.md) · [Topics](../index.md) · [Reactive collections →](collections.md)

# 5. Errors and testing with FakeClock

## Exception handling

Exceptions thrown by reaction bodies or queued actions are routed to `Reactive.setUnhandledException(Consumer<Throwable>)` (or logged via `java.util.logging` when no handler is set). The scheduler stays healthy and continues running subsequent work.

Misuse of Fluorine itself — such as creating `new Reactor()` with no scheduler, passing a negative delay, or assigning to a reactive collection with `setValue` — throws `ReactiveException` directly to the caller.

```java
import java.util.*;
import org.fluorine.*;

public class ErrorsDemo {
    public static void main(String[] args) {
        List<String> errors = new ArrayList<>();
        Reactive.setUnhandledException(err -> errors.add(err.getMessage()));

        Scheduler scheduler = new Scheduler("err");
        try (Reactor reactor = new Reactor(scheduler)) {
            reactor.add(() -> { throw new IllegalStateException("something went wrong"); });
            reactor.add(() -> System.out.println("This reaction still runs!"));
            scheduler.run(() -> {});

            try {
                Reaction.runAfter(-5);
            } catch (ReactiveException e) {
                System.out.println("API misuse: " + e.getMessage());
            }
        } finally {
            scheduler.shutdown();
            scheduler.waitFinished();
            Reactive.setUnhandledException(null);
        }

        System.out.println("Captured errors: " + errors);
    }
}
```

Output:

```text
This reaction still runs!
API misuse: delay must be a non-negative finite number
Captured errors: [something went wrong]
```

## Deterministic testing with `FakeClock`

`FakeClock` is a testing tool. Passing a `FakeClock` to `new Scheduler("test", clock)` runs the scheduler synchronously on the calling thread with no worker thread spawned:

- `clock.flush()` runs queued microtasks without firing timers.
- `clock.drain()` runs microtasks and all timers due at or before `clock.now()`.
- `clock.advance(ms)` / `clock.advance(Duration)` moves virtual time forward and runs everything that comes due in exact due-time order.

```java
import java.util.*;
import org.fluorine.*;

public class FakeClockDemo {
    public static void main(String[] args) {
        FakeClock clock = new FakeClock();
        Scheduler scheduler = new Scheduler("test", clock);
        Register<Integer> counter = new Register<>(0);
        List<Integer> log = new ArrayList<>();

        try (Reactor reactor = new Reactor(scheduler)) {
            reactor.add(() -> log.add(counter.value()));
            clock.drain();

            counter.setValue(1);
            counter.setValue(2); // coalesced before drain
            clock.drain();
        } finally {
            scheduler.shutdown();
        }

        System.out.println("Log: " + log);
    }
}
```

Output:

```text
Log: [0, 2]
```

## Timed runs in tests

With `FakeClock`, `Reaction.runAfter`, `Reaction.runNotBefore`, and `reaction.suspend` run at exact virtual timestamps with no sleeps:

```java
import java.time.Duration;
import org.fluorine.*;

public class TimedTestDemo {
    public static void main(String[] args) {
        FakeClock clock = new FakeClock();
        Scheduler scheduler = new Scheduler("timed-test", clock);
        Register<Integer> input = new Register<>(0);

        try (Reactor reactor = new Reactor(scheduler)) {
            reactor.add("poller", () -> {
                System.out.printf("poller @ %.0f ms%n", clock.now());
                if (clock.now() < 100) {
                    Reaction.runAfter(Duration.ofMillis(50));
                }
            });

            reactor.add("throttled", () -> {
                System.out.printf("throttled=%d @ %.0f ms%n", input.value(), clock.now());
                Reaction.runNotBefore(Duration.ofMillis(40));
            });

            clock.drain();

            input.setValue(1);
            clock.advance(20); // held until t = 40 ms
            input.setValue(2);
            clock.advance(80); // t = 100 ms: throttled runs at 40, poller at 50 and 100
        } finally {
            scheduler.shutdown();
        }
    }
}
```

Output:

```text
poller @ 0 ms
throttled=0 @ 0 ms
throttled=2 @ 40 ms
poller @ 50 ms
poller @ 100 ms
```

[← Schedulers, timed runs and shutdown](schedulers-and-timing.md) · [Topics](../index.md) · [Reactive collections →](collections.md)
