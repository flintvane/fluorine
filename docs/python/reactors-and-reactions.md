[← Registers](registers.md) · [Topics](../index.md) · [Schedulers and timing →](schedulers-and-timing.md)

# 3. Reactors, reactions, pausing, and weak lifetimes

A `Reactor` owns a group of reactions and binds them to one `Scheduler`.
A `Reaction` is a function whose reads are recorded,
so it runs again whenever any of its dependencies change.

## Creating a Reactor

```python
from fluorine import Reactor, Scheduler

scheduler = Scheduler("main")
reactor = Reactor(scheduler)
```

`Reactor(scheduler)` resolves its scheduler in this order:
the explicit `scheduler`, then `Scheduler.current`, then `Scheduler.default`.
When none is available, it raises `ReactiveException`.
`Reactor(None)` behaves like `Reactor()`.

When `keep_alive` is omitted, the reactor is held by its scheduler
until it is disposed or the scheduler shuts down.
See [Weak reactors](#weak-reactors-keep_alivefalse) below.

If the scheduler is already shutting down,
the new reactor starts disposed (`reactor.is_disposed` is `True`)
and creates no reactions.

`Reactor` is a context manager:
leaving a `with Reactor(...) as reactor:` block disposes the reactor.

## Adding reactions

```python
from fluorine import Reactor, Scheduler, reactive_field

scheduler = Scheduler("main")
reactor = Reactor(scheduler)

class Thermometer:
    use_celsius = reactive_field(True)
    celsius = reactive_field(20)
    fahrenheit = reactive_field(68)

thermometer = Thermometer()

def show():
    if thermometer.use_celsius:
        print(f"{thermometer.celsius} C")
    else:
        print(f"{thermometer.fahrenheit} F")

display = reactor.add("display", show)
scheduler.run(lambda: None)

thermometer.fahrenheit = 70      # not read on the last run: no new run
scheduler.run(lambda: None)

thermometer.use_celsius = False  # switches the dependency to fahrenheit
scheduler.run(lambda: None)

thermometer.fahrenheit = 72
scheduler.run(lambda: None)
print(display.name)

scheduler.shutdown()
scheduler.wait_finished()
```

Output:

```
20 C
70 F
72 F
display
```

- `add` accepts `add(fn)`, `add(fn, name="...")`, or `add("...", fn)`, and returns the new `Reaction`.
- `add` queues the first run on the reactor's scheduler. The first run is never inline.
- Dependencies are recorded on each run. A register read on an earlier run but skipped on the latest run is unsubscribed when that run finishes.
- Several writes before the reaction runs coalesce into one queued run.
- On a disposed reactor, or once its scheduler is shutting down, `add` returns `None` and creates nothing.
- `add(None)` creates a reaction with an empty function.

## Computed values

`reactor.computed(register, fn, dispose_old=False)`
adds a reaction that keeps `register` equal to the value `fn()` returns:

```python
from fluorine import Reactor, Scheduler, reactive_field

scheduler = Scheduler("main")
reactor = Reactor(scheduler)

class Person:
    first = reactive_field("Ada")
    last = reactive_field("Lovelace")
    full = reactive_field("")

person = Person()

# computed() needs the Register behind the full field.
reactor.computed(
    Person.full.get_register(person),
    lambda: f"{person.first} {person.last}",
)
reactor.add(lambda: print("full name:", person.full))
scheduler.run(lambda: None)
scheduler.run(lambda: None)

person.last = "Byron"
scheduler.run(lambda: None)
scheduler.run(lambda: None)

scheduler.shutdown()
scheduler.wait_finished()
```

Output:

```
full name: Ada Lovelace
full name: Ada Byron
```

- `computed` takes a `Register`. `Person.full.get_register(person)` returns the `Register` behind that instance's `full` field. A plain `Register` works as the target as well. The example calls `scheduler.run` twice: once for the computed reaction, and once for the reader that it wakes.
- Readers of `person.full` run only when `fn()` returns a value that differs from the stored value under the `full` field's equality function.
- When `dispose_old=True`, a replaced value that has a `dispose()` method is disposed after the new value is stored.
- Passing something other than a `Register` raises `ReactiveException`.
- A reactive collection is a `Register`, but its `.value` is read-only, so `computed` needs a plain `Register`. Passing a collection raises `ReactiveException` straight away.

## Waiting for a condition

`reactor.when(condition, action)` waits until `condition()`
returns a truthy value, then runs `action()` once:

```python
from fluorine import ReactiveObject, Reactor, Register, Scheduler

scheduler = Scheduler("main")
reactor = Reactor(scheduler)

class Playlist(ReactiveObject):
    def __init__(self) -> None:
        self.loaded = Register(False)
        self.items = Register(0)

playlist = Playlist()

reactor.when(
    lambda: playlist.loaded and playlist.items > 0,
    lambda: print("ready"),
)
scheduler.run(lambda: None)

playlist.loaded = True        # still waiting
scheduler.run(lambda: None)
playlist.items = 3            # "ready" is printed once
scheduler.run(lambda: None)
playlist.items = 4            # nothing: the wait is over
scheduler.run(lambda: None)

scheduler.shutdown()
scheduler.wait_finished()
```

Output:

```
ready
```

- `when` adds one reaction that checks the condition. Its first check is queued, like `add`, so even a condition that already holds runs `action` on a later turn.
- While `condition()` is falsy, the registers it read stay dependencies, and a later change checks again.
- Once the condition is truthy, the waiting reaction is disposed before `action` runs, so later changes do not run either again. `action` runs with recording paused, so registers it reads do not become dependencies.
- `when` returns `None`. The waiting reaction belongs to the reactor, so `reactor.dispose()` or `reactor.clear()` cancels a wait that has not fired yet.
- An exception from `condition` is reported like any reaction exception, and the wait continues. An exception from `action` is reported the same way.
- A non-callable condition raises `TypeError`.

## Pausing recording

Use `Reaction.pause` when a reaction needs to read a register
without subscribing to it.

```python
from fluorine import Reaction, Reactor, Scheduler, reactive, reactive_field

scheduler = Scheduler("main")
reactor = Reactor(scheduler)

class Shop:
    price = reactive_field(10)
    currency = reactive_field("EUR")

    @reactive
    def show_price(self) -> None:
        amount = self.price                           # subscribed
        unit = Reaction.pause(lambda: self.currency)  # not subscribed
        print(f"{amount} {unit}")

shop = Shop()
reactor.add_reactive_methods(shop)
scheduler.run(lambda: None)

shop.currency = "CHF"      # no run
scheduler.run(lambda: None)
shop.price = 12            # runs, and shows the current currency
scheduler.run(lambda: None)

class Logger:
    message = reactive_field("saved")
    prefix = reactive_field("[info]")

    @reactive
    def show_log(self) -> None:
        with Reaction.pause():
            tag = self.prefix                     # not subscribed
        print(tag, self.message)                  # subscribed

logger = Logger()
reactor.add_reactive_methods(logger)
scheduler.run(lambda: None)
logger.prefix = "[warn]"
scheduler.run(lambda: None)
logger.message = "done"
scheduler.run(lambda: None)

scheduler.shutdown()
scheduler.wait_finished()
```

Output:

```
10 EUR
12 CHF
[info] saved
[warn] done
```

- `Reaction.pause(fn)` pauses recording, calls `fn()`, returns its result, and resumes recording even when `fn` raises. Outside a reaction it simply calls `fn()`.
- `Reaction.pause()` pauses recording and returns a `PauseScope`, which is a context manager and has `dispose()`.
- Pauses nest: a pause inside a pause does nothing extra.
- A pause scope belongs to the reaction run that created it. Disposing it twice, or after that run has ended, does nothing.
- `Reaction.is_recording` is `True` while a reaction runs and records reads, and `False` outside a reaction or while paused. `Reaction.current` is the running reaction, paused or not, or `None`.

## Disposing reactions and reactors

```python
from fluorine import Reactor, Scheduler, reactive_field

scheduler = Scheduler("main")
reactor = Reactor(scheduler)

class Counter:
    count = reactive_field(0)

counter = Counter()

logger = reactor.add("logger", lambda: print("logger", counter.count))
reactor.add("doubler", lambda: print("doubler", counter.count * 2))
scheduler.run(lambda: None)

logger.dispose()           # stops the logger only
counter.count = 1
scheduler.run(lambda: None)

reactor.clear()            # stops every reaction; reactor stays usable
counter.count = 2
scheduler.run(lambda: None)

reactor.add(lambda: print("new", counter.count))
scheduler.run(lambda: None)
reactor.dispose()
print("disposed:", reactor.is_disposed)

scheduler.shutdown()
scheduler.wait_finished()
```

Output:

```
logger 0
doubler 0
doubler 2
new 2
disposed: True
```

- `reaction.dispose()` drops the reaction's subscriptions immediately, skips any queued run, and removes it from its reactor.
- `reactor.clear()` disposes every reaction of the reactor. The reactor stays usable.
- `reactor.dispose()` disposes every reaction and detaches the reactor from its scheduler.
- Disposing twice does nothing. `reaction.is_disposed` and `reactor.is_disposed` tell whether disposal happened.

## Running a reaction inline

`reaction.execute()` runs the reaction on the caller's thread
and returns when that run finishes.
It raises `ReactiveException` while a reaction is recording
or while another scheduler's turn is running.
A pending scheduled run is cleared before the inline run.

## Weak reactors (`keep_alive=False`)

`Reactor(scheduler, keep_alive=False)` is held weakly
by the scheduler and its queue,
so a queued run does not keep it alive.
The registers a reaction has read do keep the reaction,
and through it the reactor, alive.
Once the owner and those registers drop their references,
the reactor can be garbage-collected.

```python
import gc
import weakref

from fluorine import Reactor, Scheduler, reactive_field

scheduler = Scheduler("main")

class Counter:
    count = reactive_field(0)

counter = Counter()

def open_panel(source: Counter):
    panel = Reactor(scheduler, keep_alive=False)
    panel.add(lambda: print("panel sees", source.count))
    return panel

panel = open_panel(counter)
panel_ref = weakref.ref(panel)
scheduler.run(lambda: None)

del panel                  # the owner drops the panel
gc.collect()
print("collected while subscribed:", panel_ref() is None)

counter.count = 1          # the panel still reacts
scheduler.run(lambda: None)

del counter                # nothing refers to the panel any more
gc.collect()
print("collected after dropping counter:", panel_ref() is None)

scheduler.shutdown()
scheduler.wait_finished()
```

Output on CPython:

```
panel sees 0
collected while subscribed: False
panel sees 1
collected after dropping counter: True
```

CPython collects unreachable cycles on `gc.collect()`.
PyPy collects on its own garbage-collection schedule.
A reactor created with the default `keep_alive=True`
stays alive until it is disposed or its scheduler shuts down.

[← Registers](registers.md) · [Topics](../index.md) · [Schedulers and timing →](schedulers-and-timing.md)
