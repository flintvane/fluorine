[← Overview](index.md) · [Topics](../index.md) · [Reactors, reactions and pausing →](reactors-and-reactions.md)

# 2. Registers, signals, and no-.value access

A `Register` holds one value and tracks the reactions that have read it.
A `Signal` tracks reactions without storing a value.
`reactive_field`, `ReactiveObject`, and `unwrap` let you read and write
register fields on an object without writing `.value`.

## Signal and Register

A `Signal` holds no value.
`record_read()` subscribes the active recording reaction,
and `trigger_reactions()` queues its readers.

A `Register[T]` extends `Signal` with a stored value:

```python
from fluorine import Register

count: Register[int] = Register(0, name="count")
print(count.value)               # 0

count.value = 1                  # stores 1 and queues readers
print(count.set_value(1))        # False: 1 is already stored
print(count.exchange(2))         # (True, 1)
print(count)
```

Output:

```
0
False
(True, 1)
Register 'count'(2)
```

- **`register.value` (read):** returns the current value. Inside a recording reaction, the read subscribes the reaction to the register.
- **`register.value = new_value`:** stores `new_value` when it differs from the current value and queues the subscribed reactions. The write records no read.
- **`register.set_value(new_value)`:** same write as assigning `value`, and returns `True` when the value was stored or `False` when it was left as it was.
- **`register.exchange(new_value)`:** same write, and returns `(changed, old_value)`.

Creating a register needs no scheduler.
The optional `name` appears in `repr(register)`.

## Equality: what counts as a change

By default, a register compares values with `default_equals`:
Python `==`, with `NaN` treated as equal to `NaN`.
A write of a value that counts as equal stores nothing and queues nothing.

Pass `equals=` for custom value equality:

```python
from fluorine import Register

nan = Register(float("nan"))
print(nan.set_value(float("nan")))   # False: NaN counts as equal to NaN

point = Register(
    {"x": 0, "y": 0},
    equals=lambda a, b: a["x"] == b["x"] and a["y"] == b["y"],
)
print(point.set_value({"x": 0, "y": 0}))   # False: equal by coordinates
print(point.set_value({"x": 1, "y": 0}))   # True
```

Output:

```
False
False
True
```

A non-callable `equals` raises `ReactiveException`.
On a write, the equality function runs before anything is stored.
When it raises, nothing is stored and nothing is queued.

## Signal: dependencies without a value

Use a `Signal` to notify readers of an external change,
such as a window resize or a file change,
without storing a value inside Fluorine:

```python
from fluorine import Reactor, Scheduler, Signal

scheduler = Scheduler("main")
reactor = Reactor(scheduler)

resized = Signal("resized")
width = 800

def layout():
    resized.record_read()        # subscribe to the signal
    print("layout for width", width)

reactor.add(layout)
scheduler.run(lambda: None)

width = 1024
resized.trigger_reactions()      # queue the readers; nothing runs inline
scheduler.run(lambda: None)

scheduler.shutdown()
scheduler.wait_finished()
```

Output:

```
layout for width 800
layout for width 1024
```

- `record_read()` subscribes the running, recording reaction. Outside a reaction, or while recording is paused, it does nothing.
- `trigger_reactions()` queues every subscribed reaction on its scheduler.

The examples on this page use `Scheduler("main")`.
`scheduler.run(lambda: None)` waits until the reactions
queued before that call have run, as described in the [overview](index.md).

## Accessing registers without `.value`

### Descriptors (`reactive_field`)

`reactive_field(initial)` declares a class attribute
backed by one `Register` per instance.
Reading or assigning the attribute reads or writes that register,
so it works on any Python class without a base class:

```python
from fluorine import Reactor, Scheduler, reactive_field

scheduler = Scheduler("main")
reactor = Reactor(scheduler)

class Point:
    x = reactive_field(0)
    y = reactive_field(0)

point = Point()
reactor.add(lambda: print(f"({point.x}, {point.y})"))
scheduler.run(lambda: None)

point.x = 3
point.y = 4
scheduler.run(lambda: None)

# The Register behind a field is available when you need it:
print(type(Point.x.get_register(point)).__name__)

scheduler.shutdown()
scheduler.wait_finished()
```

Output:

```
(0, 0)
(3, 4)
Register
```

- `reactive_field(factory=list)` calls `factory()` for each instance, so instances never share a mutable initial value.
- `reactive_field(0, name="x", equals=...)` passes `name` and `equals` to the register.
- `Point.x` on the class itself returns the descriptor.

### `@reactive` methods

`@reactive` marks a method as a reaction.
`reactor.add_reactive_methods(obj)` adds every marked method
on `obj` and its base classes to the reactor:

```python
from fluorine import Reactor, Scheduler, reactive, reactive_field

scheduler = Scheduler("main")

class Counter:
    count = reactive_field(0)

    def __init__(self) -> None:
        self.doubled = 0

    @reactive
    def sync(self) -> None:
        self.doubled = self.count * 2
        print("doubled =", self.doubled)

counter = Counter()
reactor = Reactor(scheduler)
reactor.add_reactive_methods(counter)   # call after __init__
scheduler.run(lambda: None)

counter.count = 21
scheduler.run(lambda: None)

scheduler.shutdown()
scheduler.wait_finished()
```

Output:

```
doubled = 0
doubled = 42
```

The reaction is named after the method.
`@reactive(name="...")` gives it another name.
`add_reactive_methods` returns the list of reactions it created.

### `ReactiveObject` and `unwrap`

A subclass of `ReactiveObject` reads and writes
its plain `Register` attributes without `.value`.
`unwrap(obj)` gives the same access to an existing object
by returning a proxy around it:

```python
from fluorine import ReactiveList, ReactiveObject, Register, unwrap

class Person(ReactiveObject):
    def __init__(self, first: str, last: str) -> None:
        self.first = Register(first)
        self.last = Register(last)
        self.tags = ReactiveList(["author"])

person = Person("Ada", "Lovelace")
person.first = "Augusta"          # writes the first register
print(person.first, person.last)  # reads the registers
print(type(person.tags).__name__) # collections stay collections

class Settings:
    def __init__(self) -> None:
        self.theme = Register("light")

settings = unwrap(Settings())
settings.theme = "dark"           # writes the theme register
print(settings.theme)
```

Output:

```
Augusta Lovelace
ReactiveList
dark
```

Only plain `Register` instances are unwrapped.
Plain attributes, methods, `Signal` instances,
and reactive collections (which subclass `Register`)
are returned as they are.
Assigning a `Register` to an attribute that holds a plain `Register`
replaces the register itself.
`unwrap` raises `TypeError` for `None` and for plain values
such as numbers and strings.

[← Overview](index.md) · [Topics](../index.md) · [Reactors, reactions and pausing →](reactors-and-reactions.md)
