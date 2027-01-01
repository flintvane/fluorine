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
With a `FakeClock`, it starts no thread
and runs only when the clock is flushed, drained, or advanced.

## Thread-per-scheduler

Reactions of a reactor run on its scheduler's worker thread,
never on the thread that writes a register.

```python
import threading

from fluorine import Reactor, Register, Scheduler

scheduler = Scheduler("worker")
temperature = Register(20.0)

reactor = Reactor(scheduler)
reactor.add(lambda: print(
    "reaction on", threading.current_thread().name,
    ":", temperature.value,
))

# run() waits until the worker thread has executed the function.
scheduler.run(lambda: None)          # wait for the initial run
temperature.value = 21.5             # from the main thread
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
On a `FakeClock` scheduler, `run` runs `action` inline,
unless another scheduler's turn is running on the same thread,
in which case it raises `ReactiveException`.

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
from fluorine import FakeClock, Reaction, Reactor, Register, Scheduler

clock = FakeClock()
scheduler = Scheduler(clock=clock)
reactor = Reactor(scheduler)

running = Register(True)
frames = []

def animate():
    if not running.value:
        print("animation stopped")
        return
    frames.append(clock.time)
    Reaction.run_after(0.016)     # run again in about 16 ms

reactor.add(animate)
clock.drain()
clock.advance(0.05)
print("frames:", len(frames))

running.value = False
clock.drain()
clock.advance(1.0)
print("frames:", len(frames))
```

Output:

```
frames: 4
animation stopped
frames: 4
```

While `running.value` is `True`, each run schedules the next one.
When it becomes `False`, the reaction stops scheduling,
and a later change back to `True` wakes it through its subscription.

### `Reaction.run_not_before(delay)` and `reaction.suspend(delay)`

Holds the reaction back for `delay` seconds without queuing a run.
A trigger during the hold still counts and runs once the hold expires.
A longer hold already in place is kept.

```python
from fluorine import FakeClock, Reaction, Reactor, Register, Scheduler

clock = FakeClock()
scheduler = Scheduler(clock=clock)
reactor = Reactor(scheduler)

query = Register("")
searches = []

def search():
    text = query.value
    if text:
        searches.append((round(clock.time, 2), text))
    Reaction.run_not_before(0.3)  # at most one search per 0.3 s

reactor.add(search)
clock.drain()

query.value = "f"
clock.drain()
clock.advance(0.1)
query.value = "fl"
clock.drain()
query.value = "flu"
clock.advance(0.5)
print(searches)
```

Output:

```
[(0.3, 'flu')]
```

The three writes within 0.3 seconds lead to one search,
which sees the latest query.

Calling `Reaction.run_after` or `Reaction.run_not_before`
outside a reaction does nothing.

## AsyncioScheduler

`AsyncioScheduler` runs turns on an `asyncio` event loop.
Due turns are posted with `loop.call_soon_threadsafe`,
and delayed turns with `loop.call_later`.
Create it inside a running loop, or pass `loop=`.

```python
import asyncio

from fluorine import AsyncioScheduler, Reactor, Register

async def main() -> None:
    scheduler = AsyncioScheduler(name="aio")
    reactor = Reactor(scheduler)
    name = Register("Ada")

    reactor.add(lambda: print("hello", name.value))
    await asyncio.sleep(0.01)     # let the loop run the first turn
    name.value = "Grace"
    await asyncio.sleep(0.01)

    current = await scheduler.run_async(lambda: name.value)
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
from fluorine import Reactive, Reactor, Register, Scheduler

scheduler = Scheduler("main")
Scheduler.default = scheduler
status = Register("starting")

with Reactor() as reactor:
    reactor.add(lambda: print("status:", status.value))
    scheduler.run(lambda: None)
    status.value = "ready"
    scheduler.run(lambda: None)

Reactive.shutdown()
print("finished:", scheduler.is_finished)
status.value = "stopped"          # no reaction is left to run
print("status is now", status.value)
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
