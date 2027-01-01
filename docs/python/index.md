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

```python
from fluorine import Reactor, Scheduler, reactive, reactive_field

scheduler = Scheduler("main")
Scheduler.default = scheduler

class Person:
    first = reactive_field("Ada")
    last = reactive_field("Lovelace")

    @reactive(name="full name")
    def show(self) -> None:
        print(f"{self.first} {self.last}")

person = Person()
with Reactor() as reactor:
    reactor.add_reactive_methods(person)
    scheduler.run(lambda: None)   # wait for the initial run
    def rename() -> None:
        person.first = "Augusta"
        person.last = "Byron"

    scheduler.run(rename)         # make both writes before any reaction runs
    scheduler.run(lambda: None)   # wait for the queued run

scheduler.shutdown()
scheduler.wait_finished()
```

Output:

```
Ada Lovelace
Augusta Byron
```

`person.first` and `person.last` read and write the reactive fields.
`@reactive` marks `show`, and `reactor.add_reactive_methods(person)`
turns it into a reaction.

The scheduler runs reactions on its own worker thread.
`scheduler.run(lambda: None)` queues an empty function
and blocks until the scheduler has run everything queued before it.
This makes the printed lines appear in a fixed order.
When a reaction writes a field that another reaction reads,
that second reaction is queued later;
calling `scheduler.run(lambda: None)` once more waits for it.
Delayed runs are not covered by this wait.
The end of each example calls `scheduler.shutdown()`
and `scheduler.wait_finished()` to stop the worker thread.
Leaving the `with` block disposes the reactor.

Both writes land before the queued run starts,
so the reaction runs once more and sees both new values.
When the writes happen before the initial run,
the reaction runs only once:

```python
from fluorine import Reactor, Scheduler, reactive_field

scheduler = Scheduler("main")

class Person:
    first = reactive_field("Ada")
    last = reactive_field("Lovelace")

person = Person()
reactor = Reactor(scheduler)

def start() -> None:
    reactor.add(lambda: print(f"{person.first} {person.last}"))
    person.first = "Augusta"
    person.last = "Byron"

scheduler.run(start)              # all writes happen before the first run
scheduler.run(lambda: None)

scheduler.shutdown()
scheduler.wait_finished()
```

Output:

```
Augusta Byron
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
