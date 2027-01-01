# Errors and testing with FakeClock (Java)

## Exception handling

- Exceptions thrown by reaction bodies or queued actions are routed to `Reactive.setUnhandledException(Consumer<Throwable>)` (or logged with `java.util.logging` when unset). The scheduler stays healthy and continues running subsequent work.
- Misuse of Fluorine itself (such as `new Reactor()` with no scheduler, or calling `scheduler.execute(r)` while another reaction is recording) throws `ReactiveException` directly to the caller.

```java
import java.util.*;
import org.fluorine.*;

List<Throwable> errors = new ArrayList<>();
Reactive.setUnhandledException(errors::add);

FakeClock clock = new FakeClock();
Scheduler s = new Scheduler("err", clock);
Reactor rx = new Reactor(s);

rx.add(() -> { throw new IllegalStateException("something went wrong"); });
rx.add(() -> System.out.println("This reaction still runs!"));
clock.drain();

System.out.println("Captured errors: " + errors.size());
Reactive.setUnhandledException(null);
```

## Deterministic testing with `FakeClock`

Passing a `FakeClock` to `new Scheduler("test", clock)` runs the scheduler completely deterministically on the calling thread with no OS thread spawned:

- `clock.flush()` runs queued microtasks without firing timers.
- `clock.drain()` runs microtasks and all timers due at or before `clock.now()`.
- `clock.advance(ms)` / `clock.advance(Duration)` moves virtual time forward and runs everything that comes due in exact due-time order.

```java
FakeClock clock = new FakeClock();
Scheduler s = new Scheduler("test", clock);
Reactor rx = new Reactor(s);
Register<Integer> counter = new Register<>(0);
List<Integer> log = new ArrayList<>();

rx.add(() -> log.add(counter.value()));
clock.drain();

counter.setValue(1);
counter.setValue(2); // coalesced before drain
clock.drain();
// log is [0, 2]
```
