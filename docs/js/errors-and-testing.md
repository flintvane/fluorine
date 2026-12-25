[← Schedulers, timed runs and shutdown](schedulers-and-timing.md) · [Topics](../index.md) · [Reactive collections →](collections.md)

# 5. Errors and testing with FakeClock

Fluorine separates misuse errors thrown to the caller from runtime exceptions thrown inside reactions and queued actions.

## ReactiveException

`ReactiveException` (a subclass of `Error`) is thrown synchronously to the caller when Fluorine is misused. It is not routed to `Reactive.unhandledException`.

| Condition | Where |
| --- | --- |
| `equals` option is not a function | `new Register(initial, { equals })` |
| No scheduler available (or value is not a `Scheduler`) | `new Reactor(...)` |
| Non-`Register` passed as target | `reactor.computed(register, fn)` |
| Empty or whitespace-only scheduler name, or invalid `maxBatchMs` / `maxBatchItems` | `new Scheduler(options)` |
| Negative, `NaN`, or infinite delay | `queue`, `trigger`, `suspend`, `runAfter`, `runNotBefore` |
| Missing delay | `Reaction.runNotBefore()` |
| Calling `run` or `execute` while another scheduler's turn is running | `scheduler.run`, `reaction.execute` |
| Calling `execute` while a reaction is recording | `reaction.execute` |
| Comparing pictures from different collection instances | `version.diff(previous)` on sets, dictionaries, and multi-dictionaries |
| Invalid change in `apply` (removing a missing element, adding an existing one, updating a missing one, or unrecognised change kind) | `set.apply`, `dict.apply`, `multiDict.apply` |

## Unhandled exceptions in reactions and actions

Exceptions thrown inside a reaction function or a queued action have no caller on the stack. Fluorine catches them and passes them to `Reactive.unhandledException`, keeping the scheduler running:

```js
import { Reactive } from "./src/index.js";

Reactive.unhandledException = (error) => {
  console.error("Reaction failed:", error);
};
```

- When `Reactive.unhandledException` is `null` (the default), Fluorine logs a warning with `console.warn`.
- If the handler itself throws, both the original error and the handler error are logged with `console.warn` and the scheduler continues.
- `Reactive.report(error)` reports an error through the same handler.

## Async reactions

If a reaction function or queued action returns a Promise (or any thenable) that rejects, Fluorine attaches a rejection handler and forwards the rejection to `Reactive.unhandledException`.

Only reads made synchronously before the first `await` are recorded as dependencies of that reaction run. Reads after an `await` happen on a later turn when no reaction is recording.

## Deterministic testing with FakeClock

`FakeClock` replaces the host microtask queue and timers so tests run synchronously with full control over time:

```js
import { FakeClock, Scheduler, Reactor, Register, Reaction } from "./src/index.js";

const clock = new FakeClock();
const scheduler = new Scheduler({ name: "test", clock });
const reactor = new Reactor(scheduler);
const ticks = new Register(0);

reactor.add(() => {
  ticks.value;
  Reaction.runAfter(100);
});

clock.flush();        // runs queued microtasks (does not fire timers)
clock.advance(100);   // moves time forward by 100 ms and runs due timers + microtasks
clock.drain();        // runs all microtasks and timers due at the current time
```

- **`clock.now()` / `clock.time`:** the clock's current time in milliseconds.
- **`clock.flush()`:** runs all queued microtasks, including microtasks they queue, without firing timers.
- **`clock.drain()`:** runs every microtask and every timer due at or before the current time (including zero-delay timers).
- **`clock.advance(ms)`:** moves time forward by `ms` milliseconds and runs everything that comes due in due order, flushing microtasks after each timer. Throws if `ms` is negative, `NaN`, or infinite.
- **`Scheduler.setClock(clock)`:** sets the default clock for schedulers created without an explicit `clock` option. Pass `null` to restore `realClock`.

[← Schedulers, timed runs and shutdown](schedulers-and-timing.md) · [Topics](../index.md) · [Reactive collections →](collections.md)
