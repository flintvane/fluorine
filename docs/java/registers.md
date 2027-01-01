[← Overview](index.md) · [Topics](../index.md) · [Reactors, reactions and pausing →](reactors-and-reactions.md)

# 2. Registers and signals

A `Register<T>` holds one value and tracks every reaction that reads it. A `Signal` tracks reactions without storing a value.

## `Register<T>`

`value()` (or its alias `getValue()`) reads the current value and subscribes the active recording reaction. `setValue(newValue)` writes without recording a read and returns `true` only when the value changed. `exchange(newValue)` writes without recording a read and returns a `Register.ExchangeResult<T>(boolean changed, T oldValue)`.

```java
jshell> import org.fluorine.*;
jshell> var scheduler = new Scheduler("main");
jshell> var reactor = new Reactor(scheduler);
jshell> var price = new Register<>(100, "price");
jshell> var taxRate = new Register<>(0.08, "taxRate");
jshell> var r = reactor.add(() -> {
   ...>     double total = price.value() * (1.0 + taxRate.value());
   ...>     System.out.println(String.format("Total: %.2f", total));
   ...> });
Total: 108.00
jshell> System.out.println(price.setValue(100));
false
jshell> var prev = price.exchange(120);
Total: 129.60
jshell> System.out.println(prev);
ExchangeResult[changed=true, oldValue=100]
jshell> scheduler.shutdown();
```

Writing `100` over `100` returns `false` and does not queue the reaction. `exchange(120)` stores `120`, returns the previous value `100`, and wakes the reaction.

## Equality and `NaN`

By default, `Register<T>` compares values with `Objects.equals(a, b)`. In Java, boxed `Double.NaN` equals `Double.NaN` and `-0.0` is distinct from `0.0`, so writing `Double.NaN` over `Double.NaN` does not retrigger reactions.

Pass a `BiPredicate<T, T>` when you want custom change detection:

```java
jshell> import org.fluorine.*;
jshell> var scheduler = new Scheduler("main");
jshell> var reactor = new Reactor(scheduler);
jshell> var tag = new Register<>("alpha", "tag", String::equalsIgnoreCase);
jshell> var r = reactor.add(() -> System.out.println("Tag: " + tag.value()));
Tag: alpha
jshell> System.out.println(tag.setValue("ALPHA"));
false
jshell> var changed = tag.setValue("beta");
Tag: beta
jshell> System.out.println(changed);
true
jshell> scheduler.shutdown();
```

## `Signal`

`Signal` is the base class of `Register<T>`. Use it when you want reactive notifications without storing a value: call `recordRead()` inside a reaction and `triggerReactions()` to wake listeners.

```java
jshell> import org.fluorine.*;
jshell> var scheduler = new Scheduler("main");
jshell> var reactor = new Reactor(scheduler);
jshell> var tick = new Signal("tick");
jshell> var count = new int[]{0};
jshell> var r = reactor.add(() -> {
   ...>     tick.recordRead();
   ...>     System.out.println("Tick #" + (++count[0]));
   ...> });
Tick #1
jshell> tick.triggerReactions();
Tick #2
jshell> scheduler.shutdown();
```

## Explicit `.value()` access

The zero-dependency Java port does not include a bytecode proxy or annotation processor, so reactive values are always read through `.value()` (or `.getValue()`) and written through `.setValue(...)` or `.exchange(...)`.

[← Overview](index.md) · [Topics](../index.md) · [Reactors, reactions and pausing →](reactors-and-reactions.md)
