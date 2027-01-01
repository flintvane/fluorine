[← Reactors and reactions](reactors-and-reactions.md) · [Topics](../index.md) · [Collections →](collections.md)

# 4. Schedulers, timed runs, asyncio, and shutdown

## Thread-per-scheduler

`Scheduler("worker")` runs a dedicated daemon thread. Use `scheduler.queue(fn, delay=0.0)` for fire-and-forget work and `scheduler.run(fn)` to block for a return value (or re-raised exception). Calling `run` on the scheduler's own thread executes inline.

## Timed runs

Delays are monotonic `float` seconds (or `datetime.timedelta`):

- `Reaction.run_after(0.5)` / `reaction.trigger(0.5)`
- `Reaction.run_not_before(1.0)` / `reaction.suspend(1.0)`

A trigger arriving during a `run_not_before` hold still counts and runs once the hold expires. An earlier trigger moves a queued run earlier; a later trigger never moves it later.

## AsyncioScheduler

`AsyncioScheduler(loop=None)` schedules turns on a Python `asyncio` event loop using `call_soon_threadsafe` and `call_later`, with `await scheduler.run_async(fn)` and `await scheduler.wait_finished_async()`.

## Shutdown

`scheduler.shutdown()` disposes all reactors on that scheduler. `Reactive.shutdown()` requests shutdown on every active scheduler and waits for all other threaded schedulers to finish.

[← Reactors and reactions](reactors-and-reactions.md) · [Topics](../index.md) · [Collections →](collections.md)
