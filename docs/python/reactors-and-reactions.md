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

```pycon
>>> from fluorine import Reactor, Scheduler, reactive_field
>>> scheduler = Scheduler("main")
>>> reactor = Reactor(scheduler)
>>> class Thermometer:
...     use_celsius = reactive_field(True)
...     celsius = reactive_field(20)
...     fahrenheit = reactive_field(68)
...
>>> thermometer = Thermometer()
>>> def show():
...     if thermometer.use_celsius:
...         print(f"{thermometer.celsius} C")
...     else:
...         print(f"{thermometer.fahrenheit} F")
...
>>> display = reactor.add("display", show)
20 C
>>> thermometer.fahrenheit = 70      # not read on the last run: no new run
>>> thermometer.use_celsius = False  # switches the dependency to fahrenheit
70 F
>>> thermometer.fahrenheit = 72
72 F
>>> print(display.name)
display
>>> scheduler.shutdown()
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

```pycon
>>> from fluorine import Reactor, Scheduler, reactive_field
>>> scheduler = Scheduler("main")
>>> reactor = Reactor(scheduler)
>>> class Person:
...     first = reactive_field("Ada")
...     last = reactive_field("Lovelace")
...     full = reactive_field("")
...
>>> person = Person()
>>> # computed() needs the Register behind the full field.
>>> reaction = reactor.computed(
...     Person.full.get_register(person),
...     lambda: f"{person.first} {person.last}",
... )
>>> reaction_2 = reactor.add(lambda: print("full name:", person.full))
full name: Ada Lovelace
>>> person.last = "Byron"
full name: Ada Byron
>>> scheduler.shutdown()
```

- `computed` takes a `Register`. `Person.full.get_register(person)` returns the `Register` behind that instance's `full` field. A plain `Register` works as the target as well. During the pause after each write, the worker runs the computed reaction and then the reader that it wakes.
- Readers of `person.full` run only when `fn()` returns a value that differs from the stored value under the `full` field's equality function.
- When `dispose_old=True`, a replaced value that has a `dispose()` method is disposed after the new value is stored.
- Passing something other than a `Register` raises `ReactiveException`.
- A reactive collection is a `Register`, but its `.value` is read-only, so `computed` needs a plain `Register`. Passing a collection raises `ReactiveException` straight away.

## Waiting for a condition

`reactor.when(condition, action)` waits until `condition()`
returns a truthy value, then runs `action()` once:

```pycon
>>> from fluorine import ReactiveObject, Reactor, Register, Scheduler
>>> scheduler = Scheduler("main")
>>> reactor = Reactor(scheduler)
>>> class Playlist(ReactiveObject):
...     def __init__(self) -> None:
...         self.loaded = Register(False)
...         self.items = Register(0)
...
>>> playlist = Playlist()
>>> reactor.when(
...     lambda: playlist.loaded and playlist.items > 0,
...     lambda: print("ready"),
... )
>>> playlist.loaded = True        # still waiting
>>> playlist.items = 3            # "ready" is printed once
ready
>>> playlist.items = 4            # nothing: the wait is over
>>> scheduler.shutdown()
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

```pycon
>>> from fluorine import Reaction, Reactor, Scheduler, reactive, reactive_field
>>> scheduler = Scheduler("main")
>>> reactor = Reactor(scheduler)
>>> class Shop:
...     price = reactive_field(10)
...     currency = reactive_field("EUR")
...     @reactive
...     def show_price(self) -> None:
...         amount = self.price                           # subscribed
...         unit = Reaction.pause(lambda: self.currency)  # not subscribed
...         print(f"{amount} {unit}")
...
>>> shop = Shop()
>>> reactions = reactor.add_reactive_methods(shop)
10 EUR
>>> shop.currency = "CHF"      # no run
>>> shop.price = 12            # runs, and shows the current currency
12 CHF
>>> class Logger:
...     message = reactive_field("saved")
...     prefix = reactive_field("[info]")
...     @reactive
...     def show_log(self) -> None:
...         with Reaction.pause():
...             tag = self.prefix                     # not subscribed
...         print(tag, self.message)                  # subscribed
...
>>> logger = Logger()
>>> reactions_2 = reactor.add_reactive_methods(logger)
[info] saved
>>> logger.prefix = "[warn]"
>>> logger.message = "done"
[warn] done
>>> scheduler.shutdown()
```

- `Reaction.pause(fn)` pauses recording, calls `fn()`, returns its result, and resumes recording even when `fn` raises. Outside a reaction it simply calls `fn()`.
- `Reaction.pause()` pauses recording and returns a `PauseScope`, which is a context manager and has `dispose()`.
- Pauses nest: a pause inside a pause does nothing extra.
- A pause scope belongs to the reaction run that created it. Disposing it twice, or after that run has ended, does nothing.
- `Reaction.is_recording` is `True` while a reaction runs and records reads, and `False` outside a reaction or while paused. `Reaction.current` is the running reaction, paused or not, or `None`.

## Disposing reactions and reactors

```pycon
>>> from fluorine import Reactor, Scheduler, reactive_field
>>> scheduler = Scheduler("main")
>>> reactor = Reactor(scheduler)
>>> class Counter:
...     count = reactive_field(0)
...
>>> counter = Counter()
>>> logger = reactor.add("logger", lambda: print("logger", counter.count))
logger 0
>>> reaction = reactor.add("doubler", lambda: print("doubler", counter.count * 2))
doubler 0
>>> logger.dispose()           # stops the logger only
>>> counter.count = 1
doubler 2
>>> reactor.clear()            # stops every reaction; reactor stays usable
>>> counter.count = 2
>>> reaction_2 = reactor.add(lambda: print("new", counter.count))
new 2
>>> reactor.dispose()
>>> print("disposed:", reactor.is_disposed)
disposed: True
>>> scheduler.shutdown()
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

```pycon
>>> import gc
>>> import weakref
>>> from fluorine import Reactor, Scheduler, reactive_field
>>> scheduler = Scheduler("main")
>>> class Counter:
...     count = reactive_field(0)
...
>>> counter = Counter()
>>> def open_panel(source: Counter):
...     panel = Reactor(scheduler, keep_alive=False)
...     panel.add(lambda: print("panel sees", source.count))
...     return panel
...
>>> panel = open_panel(counter)
panel sees 0
>>> panel_ref = weakref.ref(panel)
>>> del panel                  # the owner drops the panel
>>> _ = gc.collect()
>>> print("collected while subscribed:", panel_ref() is None)
collected while subscribed: False
>>> counter.count = 1          # the panel still reacts
panel sees 1
>>> del counter                # nothing refers to the panel any more
>>> _ = gc.collect()
>>> print("collected after dropping counter:", panel_ref() is None)
collected after dropping counter: True
>>> scheduler.shutdown()
```

CPython collects unreachable cycles on `gc.collect()`.
PyPy collects on its own garbage-collection schedule.
A reactor created with the default `keep_alive=True`
stays alive until it is disposed or its scheduler shuts down.

[← Registers](registers.md) · [Topics](../index.md) · [Schedulers and timing →](schedulers-and-timing.md)
