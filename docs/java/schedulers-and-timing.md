[← Reactors, reactions and pausing](reactors-and-reactions.md) · [Topics](../index.md) · [Errors and testing with FakeClock →](errors-and-testing.md)

# 4. Schedulers, timed runs, and shutdown

## Thread-per-scheduler and `run`

`new Scheduler("name")` starts one dedicated daemon thread. Due items run in earliest-due-first, FIFO-on-tie order, in batches of up to **64 items** or **8 ms** before yielding so a self-retriggering reaction cannot starve other work.

`scheduler.run(...)` runs a `Runnable` or `Supplier<T>` synchronously on the scheduler's thread and blocks the caller until it completes. `Scheduler.setDefault(scheduler)` sets the fallback used by `new Reactor()`.

```java
import java.time.Duration;
import org.fluorine.*;

public class SchedulerDemo {
    public static void main(String[] args) {
        Scheduler scheduler = new Scheduler("worker");
        try {
            String threadName = scheduler.run(() -> Thread.currentThread().getName());
            System.out.println("Ran on: " + threadName);

            Scheduler.setDefault(scheduler);
            try (Reactor reactor = new Reactor()) {
                reactor.queue(() -> System.out.println("Queued action"));
                scheduler.run(() -> {});
            }
        } finally {
            Scheduler.setDefault(null);
            scheduler.shutdown();
            scheduler.waitFinished(Duration.ofSeconds(5));
        }
    }
}
```

Output:

```text
Ran on: fluorine-worker
Queued action
```

## `ExecutorScheduler`

To run reactions on an existing single-threaded `Executor`, wrap it in `ExecutorScheduler`. Like `Scheduler`, it supports `queue`, `run`, `shutdown`, and `waitFinished`.

```java
import java.util.concurrent.*;
import org.fluorine.*;

public class ExecutorSchedulerDemo {
    public static void main(String[] args) {
        ExecutorService single = Executors.newSingleThreadExecutor(r -> new Thread(r, "ui-loop"));
        ExecutorScheduler scheduler = new ExecutorScheduler("ui", single);
        Register<String> status = new Register<>("Idle");

        try (Reactor reactor = new Reactor(scheduler)) {
            reactor.add(() -> System.out.println(
                Thread.currentThread().getName() + ": " + status.value()));
            scheduler.run(() -> {});
            status.setValue("Running");
            scheduler.run(() -> {});
        } finally {
            scheduler.shutdown();
            scheduler.waitFinished();
            single.shutdown();
        }
    }
}
```

Output:

```text
ui-loop: Idle
ui-loop: Running
```

### Swing EDT sketch

In a Swing desktop application, pass `SwingUtilities::invokeLater` as the executor so every UI reaction runs directly on the Event Dispatch Thread:

```java
import javax.swing.*;
import org.fluorine.*;

public class SwingSketch {
    public static void attach(JLabel label, Register<String> message) {
        ExecutorScheduler edt = new ExecutorScheduler("swing-edt", SwingUtilities::invokeLater);
        Reactor reactor = new Reactor(edt);
        reactor.add(() -> label.setText(message.value()));
    }
}
```

*(Compile-checked sketch; requires a graphical display to run.)*

## Timed runs

Every timed method accepts either `double` milliseconds or `java.time.Duration`.

- `Reaction.runAfter(delay)` (static) schedules the currently running reaction to run again after `delay`. Outside a reaction it does nothing.
- `Reaction.runNotBefore(delay)` (static) throttles the currently running reaction so triggers do not run it again until at least `delay` from now. It does not queue a run by itself; outside a reaction it does nothing.
- `reaction.trigger(delay)` queues `reaction` to run after `delay`.
- `reaction.suspend(delay)` holds `reaction` until `delay` from now without queueing a run by itself.

Here is a self-scheduling countdown using `Reaction.runAfter` on a regular `Scheduler`:

```java
import java.time.Duration;
import java.util.concurrent.CountDownLatch;
import org.fluorine.*;

public class TimedRunDemo {
    public static void main(String[] args) throws InterruptedException {
        Scheduler scheduler = new Scheduler("timer");
        CountDownLatch done = new CountDownLatch(1);
        int[] remaining = {3};

        try (Reactor reactor = new Reactor(scheduler)) {
            reactor.add(() -> {
                System.out.println("Tick: " + remaining[0]);
                remaining[0]--;
                if (remaining[0] > 0) {
                    Reaction.runAfter(Duration.ofMillis(30));
                } else {
                    done.countDown();
                }
            });
            done.await();
        } finally {
            scheduler.shutdown();
            scheduler.waitFinished();
        }
    }
}
```

Output:

```text
Tick: 3
Tick: 2
Tick: 1
```

For deterministic testing of `runAfter`, `runNotBefore`, and `suspend` without sleeping, see [Errors and testing with FakeClock](errors-and-testing.md#timed-runs-in-tests).

## Global shutdown

`Reactive.shutdown()` requests shutdown on every live scheduler and waits for all other threaded schedulers to finish disposing their reactors.

```java
import org.fluorine.*;

public class GlobalShutdownDemo {
    public static void main(String[] args) {
        Scheduler a = new Scheduler("a");
        Scheduler b = new Scheduler("b");
        System.out.println("Before: a=" + a.isFinished() + " b=" + b.isFinished());
        Reactive.shutdown();
        System.out.println("After:  a=" + a.isFinished() + " b=" + b.isFinished());
    }
}
```

Output:

```text
Before: a=false b=false
After:  a=true b=true
```

[← Reactors, reactions and pausing](reactors-and-reactions.md) · [Topics](../index.md) · [Errors and testing with FakeClock →](errors-and-testing.md)
