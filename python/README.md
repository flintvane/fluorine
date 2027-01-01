# Fluorine for Python

A zero-dependency Python 3.12+ port of the [Fluorine](../README.md) reactive programming library, with inline type hints (`Register[T]` generics), thread-per-scheduler execution, an optional `AsyncioScheduler`, deterministic `FakeClock`, weak reactors (`keep_alive=False`), descriptor-based access without `.value`, and all ten reactive collections.

## Install

```bash
pip install -e ./python
```

Requires Python 3.12 or newer. No runtime dependencies; `pytest` is used for tests.

## Quick start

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
    person.first = "Augusta"
    person.last = "Byron"
    scheduler.run(lambda: None)

scheduler.shutdown()
scheduler.wait_finished()
```

Output:

```
Ada Lovelace
Augusta Byron
```

`scheduler.run(lambda: None)` waits until the reactions queued before it
have run on the scheduler's worker thread.

## Pause, timed runs, and disposal

- **Pause recording:** use `with Reaction.pause():` (reentrant context manager / disposable scope) or `Reaction.pause(fn)` to read registers without subscribing. A pause scope belongs to the reaction run that created it; disposing it twice or after the run ends is a no-op.
- **Timed runs:** delays are monotonic `float` seconds (or `datetime.timedelta`).
  - `Reaction.run_after(delay)` / `reaction.trigger(delay)` schedules a run after `delay` seconds. A later trigger can move a queued run earlier, never later.
  - `Reaction.run_not_before(delay)` / `reaction.suspend(delay)` holds the reaction until `delay` seconds from now. A trigger arriving during the hold still counts.
- **Disposal:** `reaction.dispose()` drops subscriptions immediately and cancels any queued run. `reactor.clear()` disposes all reactions while keeping the reactor usable. `reactor.dispose()` (or exiting `with Reactor(...) as reactor:`) disposes all reactions and detaches from the scheduler.
- **Weak reactors:** `Reactor(scheduler, keep_alive=False)` is held weakly by the scheduler and its priority queue, so it can be garbage-collected once unreferenced by its owner and live subscribed registers. Note: CPython collects unreachable cycles on `gc.collect()`; PyPy collects on its own GC schedule.

## Derived values

```python
from fluorine import Reactor, Scheduler, reactive_field

class Person:
    first = reactive_field("Ada")
    last = reactive_field("Lovelace")
    full = reactive_field("")

scheduler = Scheduler("main")
reactor = Reactor(scheduler)
person = Person()

reactor.computed(
    Person.full.get_register(person),   # computed() needs a Register
    lambda: f"{person.first} {person.last}",
)
reactor.add(lambda: print(person.full))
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
Ada Lovelace
Ada Byron
```

Pass `dispose_old=True` to call `old_value.dispose()` whenever a replaced value has a `dispose` method.

## Waiting for a condition (`when`)

```python
from fluorine import Reactor, Scheduler, reactive_field

class Download:
    ready = reactive_field(False)

scheduler = Scheduler("main")
reactor = Reactor(scheduler)
download = Download()

reactor.when(lambda: download.ready, lambda: print("ready!"))
scheduler.run(lambda: None)
download.ready = True
scheduler.run(lambda: None)
download.ready = False
download.ready = True     # the wait is already over
scheduler.run(lambda: None)

scheduler.shutdown()
scheduler.wait_finished()
```

Output:

```
ready!
```

The first check is always queued (never inline). Once the condition is truthy, the waiting reaction is disposed before the action runs, and the action runs with recording paused.

## Objects without `.value` and `@reactive`

Three options, all leaving reactive collections (which subclass `Register`) intact:

1. **Descriptors (`reactive_field`):** works on any Python class without inheritance.
   ```python
   from fluorine import ReactiveField, Reactor, Scheduler, reactive, reactive_field

   class Counter:
       count: ReactiveField[int] = reactive_field(0)

       def __init__(self) -> None:
           self.doubled = 0

       @reactive
       def sync(self) -> None:
           self.doubled = self.count * 2
           print("doubled =", self.doubled)

   scheduler = Scheduler("main")
   reactor = Reactor(scheduler)
   c = Counter()
   reactor.add_reactive_methods(c)   # wire after __init__
   scheduler.run(lambda: None)
   c.count = 21
   scheduler.run(lambda: None)

   scheduler.shutdown()
   scheduler.wait_finished()
   ```

   Output:

   ```
   doubled = 0
   doubled = 42
   ```

2. **Base class (`ReactiveObject`):** any plain `Register` attribute assigned on `self` reads and writes without `.value`.
3. **Proxy (`unwrap(obj)`):** wraps an existing object whose plain `Register` attributes should read and write without `.value`.

## Collections

All ten reactive collections are ported, each exposing an immutable `*Version` snapshot on `.value` with `diff(previous)` and `ChangeKind`, plus fine-grained subscriptions (per index, per element presence, per key, count, and head/tail on `ReactiveQueue`):

- `ReactiveList` (`ListVersion`, `ListChange`)
- `ReactiveArray` (`ArrayVersion`, `ListChange`)
- `ReactiveQueue` (double-ended queue)
- `ReactiveSet` (`SetVersion`, `SetChange`)
- `ReactiveSortedSet` (`SortedSetVersion`, persistent B+ tree)
- `ReactiveHashedSet` (`HashedSetVersion`, persistent 32-way HAMT)
- `ReactiveDictionary` (`DictionaryVersion`, `DictChange`)
- `ReactiveSortedDictionary` (`SortedDictionaryVersion`, persistent B+ tree)
- `ReactiveHashedDictionary` (`HashedDictionaryVersion`, persistent 32-way HAMT)
- `ReactiveMultiDictionary` (`MultiDictVersion`, `MultiDictChange`)

Index edge cases on `ReactiveList` and `ReactiveArray`: a negative index raises `IndexError` and records nothing; an index `>= len` records that index first and then raises `IndexError`. On a `ReactiveList`, a later append or insert that fills that slot wakes the reaction. `ReactiveList.pop(index=-1)` is the exception for negative indexes: like Python's `list.pop`, it counts negative indexes from the end.

## Asyncio scheduler

```python
import asyncio
from fluorine import AsyncioScheduler, Reactor, reactive_field

class Person:
    name = reactive_field("Ada")

async def main() -> None:
    scheduler = AsyncioScheduler(name="aio")
    reactor = Reactor(scheduler)
    person = Person()
    reactor.add(lambda: print(person.name))
    await asyncio.sleep(0.01)
    person.name = "Grace"
    await asyncio.sleep(0.01)
    scheduler.shutdown()
    await scheduler.wait_finished_async()

asyncio.run(main())
```

Output:

```
Ada
Grace
```

Note: a coroutine returned by a synchronous reaction function is not awaited and is closed without running; start asynchronous work explicitly, for example with `asyncio.create_task`. Asynchronous work started inside a reaction is ordinary work: its reads, including reads after an `await`, are not recorded for that reaction. Use `AsyncioScheduler` for asynchronous work, because the worker thread of a threaded `Scheduler` has no event loop, so `asyncio.create_task` or `asyncio.ensure_future` called there raises `RuntimeError`.

## Errors and testing with `FakeClock`

- Exceptions inside reactions and queued actions are caught and forwarded to `Reactive.unhandled_exception` (or logged via `logging.getLogger("fluorine")` when unset).
- `ReactiveException` is raised directly to the caller for API misuse.
- Pass `FakeClock()` to `Scheduler(clock=clock)` for instant, deterministic, single-threaded tests with `clock.flush()`, `clock.drain()`, and `clock.advance(seconds)`.

## Exported API

| Area | Exports |
| --- | --- |
| Registers & signals | `Signal`, `Register`, `default_equals` |
| No-`.value` & decorators | `ReactiveField`, `reactive_field`, `ReactiveObject`, `unwrap`, `reactive` |
| Scheduling & reactions | `Scheduler`, `AsyncioScheduler`, `Reactor`, `Reaction`, `PauseScope`, `Reactive`, `ReactiveException` |
| Clocks | `Clock`, `RealClock`, `real_clock`, `FakeClock` |
| Collections | `ChangeKind`, `ListChange`, `DictChange`, `SetChange`, `MultiDictChange`, `ReactiveList` (`ListVersion`), `ReactiveArray` (`ArrayVersion`), `ReactiveQueue`, `ReactiveSet` (`SetVersion`), `ReactiveSortedSet` (`SortedSetVersion`), `ReactiveHashedSet` (`HashedSetVersion`), `ReactiveDictionary` (`DictionaryVersion`), `ReactiveSortedDictionary` (`SortedDictionaryVersion`), `ReactiveHashedDictionary` (`HashedDictionaryVersion`), `ReactiveMultiDictionary` (`MultiDictVersion`) |

## Differences from the C# library

- **Time unit:** delays and clock timestamps are monotonic `float` seconds (also accepting `datetime.timedelta`) rather than .NET `TimeSpan`.
- **Equality:** defaults to Python `==` with `NaN == NaN` treated as equal (so writing `float("nan")` over `float("nan")` does not spuriously retrigger). `-0.0 == 0.0` is `True`. Pass `equals=` for custom equality.
- **Ambient state:** `Scheduler.current` and `Reaction.current` / `Reaction.is_recording` live in `contextvars.ContextVar`, so both threads and `asyncio` tasks are isolated without relying on the GIL.
- **Schedulers:** `Scheduler` uses one daemon thread per scheduler by default (matching C# `ThreadScheduler`, with blocking `run()` and batched turns of up to 64 items / 8 ms). Passing a `FakeClock` runs synchronously on that clock without spawning a thread. `AsyncioScheduler` runs on an `asyncio` event loop. There are no WPF, WinForms, Avalonia, or pooled schedulers.
- **Weak reactors (`keep_alive=False`):** implemented with `weakref`. Under CPython, unreachable reactor/reaction cycles are collected deterministically by `gc.collect()`; PyPy uses a tracing GC and collects on a different schedule.
- **No `.value` and `@reactive`:** uses Python descriptors (`reactive_field`), `ReactiveObject`, `unwrap`, and `@reactive` + `reactor.add_reactive_methods(obj)` instead of a C# Roslyn source generator.
- **Async functions:** a coroutine returned by a reaction function is not awaited and is closed without running, rather than becoming part of the reaction run; reads after `await` in an async task are not recorded.
- **Disposal & pause:** disposing a reaction drops its subscriptions immediately and skips any already-queued run. A pause scope belongs strictly to the reaction run that created it.
- **UI bindings:** no UI framework bindings (WPF/WinForms/Blazor/AutoNotify).
- **Pictures and collection API:** collections expose their snapshot as `.value` (a `ListVersion`, `DictionaryVersion`, `SetVersion`, ...). There are no separate `.entries` / `.values` picture properties as in the JavaScript port, and a `ReactiveQueue` does expose a tuple snapshot through `.value`. Snapshots are tuples or mappings rather than frozen JavaScript objects. `ReactiveDictionary` and `ReactiveSet` accept `None` as a key or element.
- **`Reactor(None)`:** Python cannot tell an omitted scheduler from `None`, so `Reactor(None)` behaves like `Reactor()` and uses the current scheduler, then the default.
- **Coroutines:** unlike the JavaScript port, which logs a rejected promise returned by a reaction, Python closes a returned coroutine without reporting it.

- **Multi-dictionary groups:** `get_values` returns a tuple, in value order when `value_compare` is given, rather than a set.
- **No `undefined`:** Python has no `undefined`, so `None` is the only missing value. JavaScript cases that tell a stored `undefined` from `null` or from a missing key have no separate Python counterpart.
- **Sorted option:** Python has no sorted option on `ReactiveDictionary` or `ReactiveSet`; sorted ordering is provided by `ReactiveSortedDictionary` and `ReactiveSortedSet`.
