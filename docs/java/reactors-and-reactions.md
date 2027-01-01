[← Registers and signals](registers.md) · [Topics](../index.md) · [Schedulers, timed runs and shutdown →](schedulers-and-timing.md)

# 3. Reactors, reactions, and pausing

A `Reactor` owns a group of `Reaction` instances on one `Scheduler`. Disposing the reactor disposes every reaction it owns, drops their subscriptions immediately, and cancels any queued runs. Both `Reactor` and `Reaction` implement `AutoCloseable`, so they work with `try`-with-resources.

## Dynamic dependencies

Dependencies are recorded fresh on every run. If a branch is not taken on the latest run, changing registers read only on that branch does not wake the reaction.

```java
jshell> import org.fluorine.*;
jshell> var scheduler = new Scheduler("main");
jshell> var reactor = new Reactor(scheduler);
jshell> var showDetails = new Register<>(false);
jshell> var summary = new Register<>("Ready");
jshell> var details = new Register<>("All checks passed");
jshell> var r = reactor.add("status", () -> {
   ...>     if (showDetails.value()) {
   ...>         System.out.println(summary.value() + ": " + details.value());
   ...>     } else {
   ...>         System.out.println(summary.value());
   ...>     }
   ...> });
Ready
jshell> details.setValue("Updated details");
jshell> showDetails.setValue(true);
Ready: Updated details
jshell> details.setValue("3 warnings");
Ready: 3 warnings
jshell> reactor.dispose();
jshell> details.setValue("ignored after dispose");
jshell> scheduler.shutdown();
```

Changing `details` while `showDetails` is `false` prints nothing because the last run never read `details`. Once `showDetails` becomes `true`, the reaction reads `details` and later writes to it print. Calling `reactor.clear()` disposes all current reactions while leaving the reactor usable; `reactor.dispose()` disposes the reactor itself.

## Pausing reads

`Reaction.pause()` returns a reentrant `PauseScope` (`AutoCloseable`) that temporarily suspends dependency recording for the current reaction run. Functional overloads `Reaction.pause(Supplier<T>)` and `Reaction.pause(Runnable)` are available for short untracked reads.

```java
jshell> import org.fluorine.*;
jshell> var scheduler = new Scheduler("main");
jshell> var reactor = new Reactor(scheduler);
jshell> var primary = new Register<>(10);
jshell> var secondary = new Register<>(100);
jshell> var tertiary = new Register<>(1000);
jshell> var r = reactor.add(() -> {
   ...>     int a = primary.value();
   ...>     int b;
   ...>     try (PauseScope ignored = Reaction.pause()) {
   ...>         b = secondary.value();
   ...>     }
   ...>     int c = Reaction.pause(tertiary::value);
   ...>     System.out.println("sum=" + (a + b + c) + " recording=" + Reaction.isRecording());
   ...> });
sum=1110 recording=true
jshell> secondary.setValue(200);
jshell> tertiary.setValue(2000);
jshell> primary.setValue(20);
sum=2220 recording=true
jshell> scheduler.shutdown();
```

Writes to `secondary` and `tertiary` do not wake the reaction. When `primary` changes, the next run sees the latest values of all three registers.

## Derived values with `computed`

`reactor.computed(target, fn)` keeps `target` equal to the value returned by `fn`. Downstream readers of `target` only wake when the computed value actually changes. Passing `disposeOld = true` closes the previous value whenever it is replaced and implements `AutoCloseable`.

```java
jshell> import org.fluorine.*;
jshell> var scheduler = new Scheduler("main");
jshell> var reactor = new Reactor(scheduler);
jshell> var width = new Register<>(10);
jshell> var height = new Register<>(5);
jshell> var area = new Register<>(0);
jshell> var c = reactor.computed(area, () -> width.value() * height.value());
jshell> var r = reactor.add(() -> System.out.println("area = " + area.value()));
area = 50
jshell> width.setValue(20);
area = 100
jshell> scheduler.shutdown();
```

With `disposeOld = true`, replacing an `AutoCloseable` value closes the old one after the new value is stored:

```java
jshell> import org.fluorine.*;
jshell> record Handle(String name) implements AutoCloseable {
   ...>     public void close() { System.out.println("closed " + name); }
   ...> }
jshell> var scheduler = new Scheduler("main");
jshell> var reactor = new Reactor(scheduler);
jshell> var endpoint = new Register<>("db-1");
jshell> var conn = new Register<Handle>(null);
jshell> var c = reactor.computed(conn, () -> new Handle(endpoint.value()), true);
jshell> var r = reactor.add(() -> System.out.println("using " + conn.value()));
using Handle[name=db-1]
jshell> endpoint.setValue("db-2");
closed db-1
using Handle[name=db-2]
jshell> scheduler.shutdown();
```

`computed` requires a plain `Register<T>` and throws `ReactiveException` if given a reactive collection.

## Waiting for a condition with `when`

`reactor.when(condition, action)` queues a reaction that checks `condition`. As soon as it returns `true`, the waiting reaction disposes itself and runs `action` once with recording paused.

```java
jshell> import org.fluorine.*;
jshell> var scheduler = new Scheduler("main");
jshell> var reactor = new Reactor(scheduler);
jshell> var n = new Register<>(3);
jshell> var squared = new Register<>(0);
jshell> var c = reactor.computed(squared, () -> n.value() * n.value());
jshell> reactor.when(() -> squared.value() >= 25, () ->
   ...>     System.out.println("Reached " + squared.value() + "!")
   ...> );
jshell> n.setValue(4);
jshell> n.setValue(5);
Reached 25!
jshell> n.setValue(6);
jshell> scheduler.shutdown();
```

Setting `n` to `4` keeps waiting (`16 < 25`). Setting `n` to `5` satisfies the condition once, and setting `n` to `6` does not run the action again.

## Weak reactors (`keepAlive = false`)

By default, a `Scheduler` holds strong references to its reactors so they stay alive until disposed or until the scheduler shuts down. Passing `keepAlive = false` (`new Reactor(scheduler, false)`) holds the reactor via a `WeakReference`. As in C#, a weak reactor lives only through its owner and the registers its reactions read: a register that one of its reactions has read holds that reaction, and the reaction holds its reactor. So while a register its reactions read is still reachable, the reactor stays alive even after your own reference to it is dropped. The JVM garbage collector can reclaim it, without `dispose()`, once nothing references it and those registers are gone. Queued runs do not keep it alive. The example below adds a reaction that reads no register, so dropping the reactor is enough.

```java
import java.lang.ref.WeakReference;
import org.fluorine.*;

public class WeakReactorDemo {
    public static void main(String[] args) throws InterruptedException {
        Scheduler scheduler = new Scheduler("main");
        Reactor strong = new Reactor(scheduler, false);
        WeakReference<Reactor> ref = new WeakReference<>(strong);
        strong.add(() -> System.out.println("keepAlive=" + ref.get().keepAlive()));
        scheduler.run(() -> {});

        // Drop the only strong reference and invite GC.
        strong = null;
        for (int i = 0; i < 20 && ref.get() != null; i++) {
            System.gc();
            Thread.sleep(20);
        }
        System.out.println("collected: " + (ref.get() == null));

        scheduler.shutdown();
        scheduler.waitFinished();
    }
}
```

Output:

```text
keepAlive=false
collected: true
```

Garbage collection timing is JVM-dependent, so prefer explicit `dispose()` or `try`-with-resources whenever a lifetime is known.

[← Registers and signals](registers.md) · [Topics](../index.md) · [Schedulers, timed runs and shutdown →](schedulers-and-timing.md)
