[Topics](../index.md) · [Registers, signals and descriptors →](registers.md)

# 1. Fluorine for Python: overview and first reaction

Fluorine for Python is a zero-dependency Python 3.12+ port in the `python/` folder of this repository, with inline type hints (`Register[T]` generics), thread-per-scheduler execution, an optional `AsyncioScheduler`, deterministic `FakeClock`, weak reactors (`keep_alive=False`), descriptor-based access without `.value`, and all ten reactive collections.

## Installing

```bash
pip install -e ./python
```

## Your first reaction

```python
from fluorine import Reactive, Reactor, Register, Scheduler

scheduler = Scheduler("main")
Scheduler.default = scheduler

first = Register("Ada")
last = Register("Lovelace")

with Reactor() as reactor:
    reactor.add("full name", lambda: print(f"{first.value} {last.value}"))
    scheduler.run(lambda: None)
    first.value = "Augusta"
    last.value = "Byron"
    scheduler.run(lambda: None)

Reactive.shutdown()
```

## How the Python port works

- **Thread-per-scheduler by default.** Each `Scheduler` owns a dedicated daemon worker thread, following C# `ThreadScheduler` semantics, including blocking `scheduler.run(fn)`.
- **Bounded turns.** Due items drain in batches of up to 64 items or 8 ms (`max_batch_items`, `max_batch_seconds`), yielding between batches.
- **Context-isolated ambient state.** `Scheduler.current` and `Reaction.is_recording` use `contextvars`, so both OS threads and `asyncio` tasks stay isolated.
- **Optional asyncio and deterministic tests.** Use `AsyncioScheduler` on an `asyncio` event loop, or `Scheduler(clock=FakeClock())` for instant, single-threaded tests.

[Topics](../index.md) · [Registers, signals and descriptors →](registers.md)
