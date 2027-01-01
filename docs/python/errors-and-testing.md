[← Collections](collections.md) · [Topics](../index.md)

# 6. Errors and testing with FakeClock

## Error handling

Exceptions raised by reactions or queued actions do not stop the scheduler; they are forwarded to `Reactive.unhandled_exception`:

```python
from fluorine import Reactive

errors: list[BaseException] = []
Reactive.unhandled_exception = errors.append
```

API misuse (such as creating a `Reactor` without a scheduler, or calling `Reaction.run_after` outside a reaction) raises `ReactiveException` directly to the caller.

## Deterministic tests with `FakeClock`

```python
from fluorine import FakeClock, Reactor, Register, Reaction, Scheduler

clock = FakeClock()
sched = Scheduler(clock=clock)
reactor = Reactor(sched)
reg = Register(0)
seen: list[int] = []

reactor.add(lambda: seen.append(reg.value))
clock.drain()          # runs due microtasks and due timers
assert seen == [0]

clock.advance(0.5)     # moves fake time forward by 0.5 seconds
```

- `clock.flush()` runs queued microtasks only (stops at the batch yield boundary).
- `clock.drain()` runs all microtasks and due timers at the current time.
- `clock.advance(seconds)` advances time and runs timers in due order.

[← Collections](collections.md) · [Topics](../index.md)
