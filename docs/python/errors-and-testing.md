[← Collections](collections.md) · [Topics](../index.md)

# 6. Errors and testing with FakeClock

Fluorine separates misuse errors raised to the caller
from exceptions raised inside reactions and queued actions.

## ReactiveException

`ReactiveException` is raised directly to the caller
when Fluorine is misused.
It is not routed to `Reactive.unhandled_exception`.

```python
from fluorine import ReactiveException, Reactor, Scheduler

Scheduler.default = None
try:
    Reactor()
except ReactiveException as error:
    print("ReactiveException:", error)

scheduler = Scheduler("main")
try:
    scheduler.queue(lambda: None, delay=-1)
except ReactiveException as error:
    print("ReactiveException:", error)
scheduler.shutdown()
```

Output:

```
ReactiveException: A reactor requires a scheduler.
ReactiveException: delay must be a non-negative finite number of seconds
```

| Condition | Where |
| --- | --- |
| `equals` is not callable | `Register(initial, equals=...)`, collections |
| No scheduler available | `Reactor()` |
| Non-`Register`, or a reactive collection, passed as target | `reactor.computed(register, fn)` |
| Empty or whitespace-only name, or invalid batch limits | `Scheduler(...)` |
| Negative, `NaN`, or infinite delay | `queue`, `trigger`, `suspend`, `run_after`, `run_not_before` |
| `run` after shutdown has begun | `scheduler.run` |
| `execute` while a reaction is recording, or while another scheduler's turn is running | `reaction.execute()` |
| Comparing pictures from different collection instances | `picture.diff(previous)` on sets, dictionaries, and multi-dictionaries |
| Invalid change | `apply(changes)` |

Exceptions raised by user code keep their own types.
For example, a missing list index raises `IndexError`.

## Unhandled exceptions in reactions and actions

Exceptions raised inside a reaction or a queued action
have no caller waiting for them.
Fluorine catches them and passes them to `Reactive.unhandled_exception`,
and the scheduler keeps running:

```python
from fluorine import Reactive, Reactor, Scheduler, reactive, reactive_field

errors: list[BaseException] = []
Reactive.unhandled_exception = errors.append

scheduler = Scheduler("main")
reactor = Reactor(scheduler)

class Calculator:
    divisor = reactive_field(2)

    @reactive
    def show(self) -> None:
        print("10 /", self.divisor, "=", 10 // self.divisor)

calculator = Calculator()
reactor.add_reactive_methods(calculator)
scheduler.run(lambda: None)

calculator.divisor = 0        # the reaction raises ZeroDivisionError
scheduler.run(lambda: None)
print("reported:", [type(e).__name__ for e in errors])

calculator.divisor = 5        # the scheduler keeps running
scheduler.run(lambda: None)

scheduler.shutdown()
scheduler.wait_finished()
```

Output:

```
10 / 2 = 5
reported: ['ZeroDivisionError']
10 / 5 = 2
```

- When `Reactive.unhandled_exception` is `None` (the default), Fluorine logs a warning with `logging.getLogger("fluorine")`.
- When the handler itself raises, both exceptions are logged and the scheduler continues.
- `Reactive.report(error)` reports an error through the same handler.

## Coroutines

A reaction is a synchronous function.
When a reaction or queued action returns a coroutine,
Fluorine closes it without awaiting it, and the coroutine body does not run.
Call `asyncio.ensure_future` or `asyncio.create_task` inside the reaction
to start asynchronous work.
Do this on an `AsyncioScheduler`, whose reactions run on the event loop thread.
The worker thread of a threaded `Scheduler` has no event loop,
so those calls raise `RuntimeError` there, which is reported as an unhandled exception.

Asynchronous work started inside a reaction is ordinary work.
It neither extends the run nor adds subscriptions,
so its reads, including reads after an `await`, are not recorded for that reaction.

## Deterministic testing with `FakeClock`

`Scheduler(clock=FakeClock())` starts no worker thread.
Time and queued turns move only when the test moves them,
so tests are instant and deterministic:

```python
from fluorine import FakeClock, Reaction, Reactor, Scheduler, reactive, reactive_field

clock = FakeClock()
scheduler = Scheduler(clock=clock)   # no worker thread
reactor = Reactor(scheduler)

class Timer:
    ticks = reactive_field(0)

    def __init__(self) -> None:
        self.runs: list[tuple[float, int]] = []

    @reactive
    def tick(self) -> None:
        self.runs.append((clock.time, self.ticks))
        Reaction.run_after(1.0)

timer = Timer()
reactor.add_reactive_methods(timer)
clock.flush()          # runs queued turns, but no timers
print(timer.runs)

clock.advance(2.5)     # moves time forward and runs due timers
print(timer.runs)

timer.ticks = 7
clock.drain()          # runs turns and timers due at the current time
print(timer.runs)
```

Output:

```
[(0.0, 0)]
[(0.0, 0), (1.0, 0), (2.0, 0)]
[(0.0, 0), (1.0, 0), (2.0, 0), (2.5, 7)]
```

- **`clock.now()`** and **`clock.time`:** the current fake time in seconds.
- **`clock.flush()`:** runs queued turns, including turns they queue, without firing timers.
- **`clock.drain()`:** runs every queued turn and every timer due at or before the current time.
- **`clock.advance(seconds)`:** moves time forward and runs everything that comes due, in due order. A negative, `NaN`, or infinite value raises `ValueError`.
- **`Scheduler.set_clock(clock)`:** sets the default clock for schedulers created without `clock=`. `Scheduler.set_clock(None)` restores the real clock.

[← Collections](collections.md) · [Topics](../index.md)
