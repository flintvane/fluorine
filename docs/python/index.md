[Topics](../index.md) · [Registers, signals and descriptors →](registers.md)

# 1. Fluorine for Python: overview and first reaction

Fluorine for Python is a zero-dependency Python 3.12+ port in the `python/` folder of this repository, with inline type hints (`Register[T]` generics), thread-per-scheduler execution, an optional `AsyncioScheduler`, deterministic `FakeClock`, weak reactors (`keep_alive=False`), descriptor-based access without `.value`, and all ten reactive collections.

State lives in registers.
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
from fluorine import Reactor, Register, Scheduler

scheduler = Scheduler("main")
Scheduler.default = scheduler

first = Register("Ada")
last = Register("Lovelace")

with Reactor() as reactor:
    reactor.add("full name", lambda: print(f"{first.value} {last.value}"))
    scheduler.run(lambda: None)   # wait for the initial run
    first.value = "Augusta"
    last.value = "Byron"
    scheduler.run(lambda: None)   # wait for the queued run

scheduler.shutdown()
scheduler.wait_finished()
```

Output:

```
Ada Lovelace
Augusta Byron
```

The scheduler runs reactions on its own worker thread.
`scheduler.run(lambda: None)` blocks until the work
queued before it has finished,
so the printed lines appear in a fixed order.
Leaving the `with` block disposes the reactor.

Both writes land before the queued run starts,
so the reaction runs once more and sees both new values.
When the writes happen before the initial run,
the reaction runs only once:

```python
from fluorine import Reactor, Register, Scheduler

scheduler = Scheduler("main")
first = Register("Ada")
last = Register("Lovelace")
reactor = Reactor(scheduler)

reactor.add(lambda: print(f"{first.value} {last.value}"))
first.value = "Augusta"
last.value = "Byron"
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
- **Optional asyncio and deterministic tests.** Use `AsyncioScheduler` on an `asyncio` event loop, or `Scheduler(clock=FakeClock())` for instant, single-threaded tests.

## What is exported

| Area | Exports |
| --- | --- |
| Registers & signals | `Signal`, `Register`, `default_equals` |
| No-`.value` access | `ReactiveField`, `reactive_field`, `ReactiveObject`, `unwrap`, `reactive` |
| Scheduling & reactions | `Scheduler`, `AsyncioScheduler`, `Reactor`, `Reaction`, `PauseScope`, `Reactive`, `ReactiveException` |
| Clocks | `Clock`, `RealClock`, `real_clock`, `FakeClock` |
| Collections | `ChangeKind`, `ListChange`, `DictChange`, `SetChange`, `MultiDictChange`, `ReactiveList` (`ListVersion`), `ReactiveArray` (`ArrayVersion`), `ReactiveQueue`, `ReactiveSet` (`SetVersion`), `ReactiveSortedSet` (`SortedSetVersion`), `ReactiveHashedSet` (`HashedSetVersion`), `ReactiveDictionary` (`DictionaryVersion`), `ReactiveSortedDictionary` (`SortedDictionaryVersion`), `ReactiveHashedDictionary` (`HashedDictionaryVersion`), `ReactiveMultiDictionary` (`MultiDictVersion`) |

[Topics](../index.md) · [Registers, signals and descriptors →](registers.md)
