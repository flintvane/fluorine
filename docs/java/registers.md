# Registers and signals (Java)

## `Register<T>`

A `Register<T>` stores one value and tracks which reactions have read it.

```java
import org.fluorine.*;

FakeClock clock = new FakeClock();
Scheduler scheduler = new Scheduler("demo", clock);
Reactor reactor = new Reactor(scheduler);

Register<Integer> price = new Register<>(100, "price");
Register<Double> taxRate = new Register<>(0.08, "taxRate");

reactor.add(() -> {
    double total = price.value() * (1.0 + taxRate.value());
    System.out.printf("Total: %.2f%n", total);
});
clock.drain();

price.setValue(100); // identical value -> no re-run
price.setValue(120); // changed -> queues reaction
clock.drain();
```

## Equality and `NaN`

By default, `Register<T>` compares values with `Objects.equals(a, b)`. In Java, boxed `Double.NaN` equals `Double.NaN` and `-0.0` is distinct from `0.0`, so writing `Double.NaN` over `Double.NaN` does not spuriously retrigger reactions.

Pass a custom `BiPredicate<T, T>` when you want custom change detection:

```java
Register<String> tag = new Register<>("alpha", "tag", String::equalsIgnoreCase);
boolean changed = tag.setValue("ALPHA"); // false: no re-run
```

## `exchange` and `Signal`

- `register.exchange(newValue)` writes without recording a read and returns `Register.ExchangeResult<T>(boolean changed, T oldValue)`.
- `Signal` is a register with no value: call `recordRead()` inside a reaction and `triggerReactions()` to wake listeners.

```java
Signal tick = new Signal("tick");
reactor.add(() -> {
    tick.recordRead();
    System.out.println("Tick!");
});
clock.drain();
tick.triggerReactions();
clock.drain();
```
