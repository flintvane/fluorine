# Reactors, reactions, and pausing (Java)

## Reactors and lifetimes

A `Reactor` owns a group of `Reaction` instances on a single `Scheduler`. It implements `AutoCloseable`, so you can scope reactions with try-with-resources or call `dispose()` / `clear()` explicitly.

```java
import org.fluorine.*;

FakeClock clock = new FakeClock();
Scheduler scheduler = new Scheduler("demo", clock);

try (Reactor reactor = new Reactor(scheduler)) {
    Register<Boolean> showDetails = new Register<>(false);
    Register<String> summary = new Register<>("Ready");
    Register<String> details = new Register<>("All checks passed");

    reactor.add("status", () -> {
        if (showDetails.value()) {
            System.out.println(summary.value() + ": " + details.value());
        } else {
            System.out.println(summary.value());
        }
    });
    clock.drain();

    // details was not read -> changing it does not trigger the reaction
    details.setValue("Updated details");
    clock.drain();

    showDetails.setValue(true);
    clock.drain();
}
```

Passing `keepAlive = false` (`new Reactor(scheduler, false)`) holds the reactor via a `WeakReference` in the scheduler so it can be garbage-collected once unreferenced.

## Pausing reads

`Reaction.pause()` returns a reentrant `PauseScope` (`AutoCloseable`) that temporarily suspends dependency recording for the current reaction run.

```java
reactor.add(() -> {
    int a = primary.value(); // subscribed
    int b;
    try (PauseScope ignored = Reaction.pause()) {
        b = secondary.value(); // NOT subscribed
    }
    int c = Reaction.pause(tertiary::value); // shorthand
    System.out.println(a + b + c);
});
```

## `computed` and `when`

```java
Register<Integer> n = new Register<>(3);
Register<Integer> squared = new Register<>(0);
reactor.computed(squared, () -> n.value() * n.value());

// Wait once for a condition; disposes itself before running the action paused
reactor.when(() -> squared.value() >= 25, () -> System.out.println("Reached 25!"));
clock.drain();

n.setValue(5);
clock.drain();
```
