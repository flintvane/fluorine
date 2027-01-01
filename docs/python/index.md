[Topics](../index.md) · [Registers, signals and descriptors →](registers.md)

# 1. Fluorine for Python: overview and first reaction

Fluorine for Python is a zero-dependency Python 3.12+ port in the `python/` folder of this repository, with inline type hints (`Register[T]` generics), thread-per-scheduler execution, an optional `AsyncioScheduler`, weak reactors (`keep_alive=False`), descriptor-based access without `.value`, and all ten reactive collections.

State lives in registers.
A `reactive_field` gives each instance its own register,
and you read and write it as an ordinary attribute.
A reaction does not declare what it reads:
every register it touches while running becomes a dependency,
and a later change queues the reaction again.
Dependencies are recorded fresh on every run.

## Installing

```bash
pip install -e ./python
```

## Your first reaction

```pycon
>>> from fluorine import Reactor, Scheduler, reactive, reactive_field
>>> scheduler = Scheduler("main")
>>> Scheduler.default = scheduler
>>> class Person:
...     first = reactive_field("Ada")
...     last = reactive_field("Lovelace")
...     @reactive(name="full name")
...     def show(self) -> None:
...         print(f"{self.first} {self.last}")
...
>>> person = Person()
>>> reactor = Reactor()
>>> reactions = reactor.add_reactive_methods(person)
Ada Lovelace
>>> person.first = "Augusta"; person.last = "Byron"
Augusta Byron
>>> scheduler.shutdown()
```

`person.first` and `person.last` read and write the reactive fields.
`@reactive` marks `show`, and `reactor.add_reactive_methods(person)`
turns it into a reaction.

The scheduler runs reactions on its own worker thread.
In these interactive sessions, each prompt is a pause long enough
for the worker to run the queued reactions,
so their output appears under the line that triggered them.
In a script, `scheduler.run(lambda: None)` waits for the reactions already queued;
call it again for each chained reaction that queues another one.
This wait does not include delayed runs.
Each session ends with `scheduler.shutdown()`,
which disposes the scheduler's reactors and stops its worker thread.

Both writes land before the queued run starts,
so the reaction runs once more and sees both new values.
When the writes happen before the initial run,
the reaction runs only once.
Here `scheduler.run(start)` adds the reaction and makes both changes
together on the worker thread:

```pycon
>>> from fluorine import Reactor, Scheduler, reactive_field
>>> scheduler = Scheduler("main")
>>> class Person:
...     first = reactive_field("Ada")
...     last = reactive_field("Lovelace")
...
>>> person = Person()
>>> reactor = Reactor(scheduler)
>>> # Add the reaction and change both names together on the worker thread.
>>> def start() -> None:
...     reactor.add(lambda: print(f"{person.first} {person.last}"))
...     person.first = "Augusta"
...     person.last = "Byron"
...
>>> scheduler.run(start)
Augusta Byron
>>> scheduler.shutdown()
```

## How the Python port works

- **Thread-per-scheduler by default.** Each `Scheduler` owns a dedicated daemon worker thread, following C# `ThreadScheduler` semantics, including blocking `scheduler.run(fn)`.
- **Bounded turns.** Due items drain in batches of up to 64 items or 8 ms (`max_batch_items`, `max_batch_seconds`), yielding between batches.
- **Context-isolated ambient state.** `Scheduler.current` and `Reaction.is_recording` use `contextvars`, so both OS threads and `asyncio` tasks stay isolated.
- **Optional asyncio.** Use `AsyncioScheduler` on an `asyncio` event loop. For deterministic tests with `FakeClock`, see [Errors and testing with FakeClock](errors-and-testing.md).

## What is exported

| Area | Exports |
| --- | --- |
| Registers & signals | `Signal`, `Register`, `default_equals` |
| No-`.value` access | `ReactiveField`, `reactive_field`, `ReactiveObject`, `unwrap`, `reactive` |
| Scheduling & reactions | `Scheduler`, `AsyncioScheduler`, `Reactor`, `Reaction`, `PauseScope`, `Reactive`, `ReactiveException` |
| Clocks | `Clock`, `RealClock`, `real_clock`, `FakeClock` |
| Collections | `ChangeKind`, `ListChange`, `DictChange`, `SetChange`, `MultiDictChange`, `ReactiveList` (`ListVersion`), `ReactiveArray` (`ArrayVersion`), `ReactiveQueue`, `ReactiveSet` (`SetVersion`), `ReactiveSortedSet` (`SortedSetVersion`), `ReactiveHashedSet` (`HashedSetVersion`), `ReactiveDictionary` (`DictionaryVersion`), `ReactiveSortedDictionary` (`SortedDictionaryVersion`), `ReactiveHashedDictionary` (`HashedDictionaryVersion`), `ReactiveMultiDictionary` (`MultiDictVersion`) |

[Topics](../index.md) · [Registers, signals and descriptors →](registers.md)
