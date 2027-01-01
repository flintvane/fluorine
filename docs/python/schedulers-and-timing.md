[← Reactors and reactions](reactors-and-reactions.md) · [Topics](../index.md) · [Collections →](collections.md)

# 4. Schedulers, timed runs, asyncio, and shutdown

A `Scheduler` runs reactions and queued actions one at a time,
in due-time order and, for equal due times, in queue order.

## Creating a Scheduler

```python
from fluorine import Scheduler

scheduler = Scheduler("main")
custom = Scheduler("ui", max_batch_seconds=0.008, max_batch_items=64)
```

- **`name`:** optional non-empty label. An empty or whitespace-only name raises `ReactiveException`.
- **`clock`:** optional clock for this scheduler. It defaults to `Scheduler.clock`, then the real monotonic clock.
- **`max_batch_seconds`:** time budget per batch in seconds (default `0.008`).
- **`max_batch_items`:** maximum items drained in one batch (default `64`).

With the real clock, the scheduler starts a dedicated daemon thread
named `fluorine-<name>`.
For testing without a worker thread, see [Errors and testing with FakeClock](errors-and-testing.md).

## Thread-per-scheduler

Reactions of a reactor run on its scheduler's worker thread,
never on the thread that writes a register.

```python
import threading

from fluorine import Reactor, Scheduler, reactive, reactive_field

scheduler = Scheduler("worker")

class Thermostat:
    temperature = reactive_field(20.0)

    @reactive
    def show(self) -> None:
        print(
            "reaction on", threading.current_thread().name,
            ":", self.temperature,
        )

thermostat = Thermostat()
reactor = Reactor(scheduler)
reactor.add_reactive_methods(thermostat)

# run() waits until the worker thread has executed the function.
scheduler.run(lambda: None)          # wait for the initial run
thermostat.temperature = 21.5        # from the main thread
scheduler.run(lambda: None)          # wait for the queued run

total = scheduler.run(lambda: sum(range(5)))
print("run returned", total)

scheduler.queue(lambda: print("queued action"))
scheduler.run(lambda: None)

scheduler.shutdown()
scheduler.wait_finished()
```

Output:

```
reaction on fluorine-worker : 20.0
reaction on fluorine-worker : 21.5
run returned 10
queued action
```

### `queue`

`scheduler.queue(action, delay=0.0)` places `action` on the queue,
optionally after `delay` seconds, and returns immediately.
`reactor.queue(...)` queues on the reactor's scheduler.
A `None` action does nothing.
After shutdown has begun, the action is dropped.

### `run`

`scheduler.run(action)` runs `action` on the scheduler
and returns its result.
From another thread, it queues `action` and blocks
until the worker thread has run it.
Called on the scheduler's own thread, it runs `action` inline.
An exception raised by `action` is raised again in the caller
and is not passed to `Reactive.unhandled_exception`:

```python
from fluorine import Scheduler

scheduler = Scheduler("calc")

def parse():
    return int("not a number")

try:
    scheduler.run(parse)
except ValueError as error:
    print("caller sees:", error)

scheduler.shutdown()
scheduler.wait_finished()
```

Output:

```
caller sees: invalid literal for int() with base 10: 'not a number'
```

After shutdown has begun, `run` raises `ReactiveException`.
On the worker thread itself, `run` executes `action` inline.

## Current and default scheduler

- **`Scheduler.current`:** the scheduler whose turn is running on the current thread or `asyncio` task, or `None`.
- **`Scheduler.default`:** optional fallback scheduler used by `Reactor()` when no scheduler is passed and no turn is running.
- **`Scheduler.now()`** and **`scheduler.now()`:** current monotonic time in seconds.

## Timed runs

Delays are `float` seconds, or a `datetime.timedelta`.
A negative, `NaN`, or infinite delay raises `ReactiveException`.

### `Reaction.run_after(delay)` and `reaction.trigger(delay)`

Queues another run `delay` seconds from now.
An earlier trigger, such as a register write, still runs the reaction sooner.

```python
import threading

from fluorine import Reaction, Reactor, Scheduler, reactive, reactive_field

scheduler = Scheduler("main")
reactor = Reactor(scheduler)
three_frames = threading.Event()
stopped = threading.Event()

class Animation:
    running = reactive_field(True)

    def __init__(self) -> None:
        self.frames = 0

    @reactive
    def animate(self) -> None:
        if not self.running:
            print("animation stopped")
            stopped.set()
            return
        self.frames += 1
        if self.frames == 1:
            print("animation started")
        if self.frames == 3:
            three_frames.set()
        Reaction.run_after(0.05)      # run again in about 50 ms

animation = Animation()
reactor.add_reactive_methods(animation)
three_frames.wait(timeout=2)

animation.running = False
stopped.wait(timeout=2)

scheduler.shutdown()
scheduler.wait_finished()
```

Output:

```
animation started
animation stopped
```

The animation starts with its first run.
While `animation.running` is `True`, each run schedules the next one.
When it becomes `False`, the subscription wakes the reaction immediately,
and the reaction stops scheduling further runs.
The events above make the script wait until each state is reached.

### `Reaction.run_not_before(delay)` and `reaction.suspend(delay)`

Holds the reaction back for `delay` seconds without queuing a run.
A trigger during the hold still counts and runs once the hold expires.
A longer hold already in place is kept.

```python
import threading

from fluorine import Reaction, Reactor, Scheduler, reactive, reactive_field

scheduler = Scheduler("main")
reactor = Reactor(scheduler)
searched = threading.Event()

class SearchBox:
    query = reactive_field("")

    def __init__(self) -> None:
        self.searches: list[str] = []

    @reactive
    def search(self) -> None:
        text = self.query
        Reaction.run_not_before(0.2)  # wait at least 0.2 s before searching again
        if text:
            self.searches.append(text)
            searched.set()

box = SearchBox()
reactor.add_reactive_methods(box)
scheduler.run(lambda: None)

def type_queries() -> None:
    box.query = "f"
    box.query = "fl"
    box.query = "flu"

scheduler.run(type_queries)
searched.wait(timeout=2)
print(scheduler.run(lambda: list(box.searches)))

scheduler.shutdown()
scheduler.wait_finished()
```

Output:

```
['flu']
```

The three writes happen while the reaction is held back.
They lead to one search, which sees the latest query.

For writing tests of timed runs without waiting,
see [Errors and testing with FakeClock](errors-and-testing.md).

## AsyncioScheduler

`AsyncioScheduler` runs turns on an `asyncio` event loop.
Due turns are posted with `loop.call_soon_threadsafe`,
and delayed turns with `loop.call_later`.
Create it inside a running loop, or pass `loop=`.

```python
import asyncio

from fluorine import AsyncioScheduler, Reactor, reactive_field

class Person:
    name = reactive_field("Ada")

async def main() -> None:
    scheduler = AsyncioScheduler(name="aio")
    reactor = Reactor(scheduler)
    person = Person()

    reactor.add(lambda: print("hello", person.name))
    await asyncio.sleep(0.01)     # let the loop run the first turn
    person.name = "Grace"
    await asyncio.sleep(0.01)

    current = await scheduler.run_async(lambda: person.name)
    print("run_async returned", current)

    scheduler.shutdown()
    await scheduler.wait_finished_async()
    print("finished:", scheduler.is_finished)

asyncio.run(main())
```

Output:

```
hello Ada
hello Grace
run_async returned Grace
finished: True
```

- **`await scheduler.run_async(action)`:** queues `action` on the loop and awaits its result. An exception raised by `action` is raised in the awaiting coroutine.
- **`scheduler.run(action)`:** from another thread, queues `action` and blocks for the result. On the loop thread, outside another scheduler's turn, it runs `action` inline.
- **`await scheduler.wait_finished_async()`:** waits until shutdown has finished.
- Creating an `AsyncioScheduler()` outside a running loop, without `loop=`, raises `RuntimeError`.

Reactions stay synchronous functions.
See [Errors and testing](errors-and-testing.md) for coroutines.

## Shutdown

```python
from fluorine import Reactive, Reactor, Register, Scheduler, unwrap

scheduler = Scheduler("main")
Scheduler.default = scheduler

class Server:
    def __init__(self) -> None:
        self.status = Register("starting")

server = unwrap(Server())

with Reactor() as reactor:
    reactor.add(lambda: print("status:", server.status))
    scheduler.run(lambda: None)
    server.status = "ready"
    scheduler.run(lambda: None)

Reactive.shutdown()
print("finished:", scheduler.is_finished)
server.status = "stopped"         # no reaction is left to run
print("status is now", server.status)
```

Output:

```
status: starting
status: ready
finished: True
status is now stopped
```

- `scheduler.shutdown()` requests shutdown and returns immediately. `scheduler.is_finishing` becomes `True`.
- Queued work that has not started is dropped, and all reactors on the scheduler are disposed. Then `scheduler.is_finished` becomes `True`.
- `scheduler.wait_finished(timeout=None)` blocks until shutdown has finished.
- Calling `shutdown()` a second time does nothing.
- `Reactive.shutdown()` requests shutdown on every active scheduler and waits for the other threaded schedulers to finish. A `FakeClock` scheduler finishes when its clock is next flushed or drained.

[← Reactors and reactions](reactors-and-reactions.md) · [Topics](../index.md) · [Collections →](collections.md)
