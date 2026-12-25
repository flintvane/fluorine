[← Reactors, reactions and pausing](reactors-and-reactions.md) · [Topics](../index.md) · [Errors and testing with FakeClock →](errors-and-testing.md)

# 4. Schedulers, timed runs and shutdown

A `Scheduler` runs reactions and queued actions one at a time on the JavaScript event loop.

## Creating a Scheduler

```js
import { Scheduler } from "./src/index.js";

const scheduler = new Scheduler("main");
const custom = new Scheduler({
  name: "ui",
  maxBatchMs: 8,
  maxBatchItems: 64,
});
```

Options:

- **`name`:** optional non-empty label used by `toString()`. Passing an empty or whitespace-only string throws `ReactiveException`.
- **`clock`:** optional clock for this scheduler (defaults to `Scheduler.clock`, then `realClock`).
- **`maxBatchMs`:** time budget per turn in milliseconds (default `8`). Must be a non-negative finite number.
- **`maxBatchItems`:** maximum items drained in one turn (default `64`). Must be a positive integer.

## Event-loop scheduling and batching

- Work that is already due is posted with `queueMicrotask`, so the current JavaScript turn finishes before any reaction runs.
- Once a turn begins, the scheduler drains due items in due-time order (breaking ties by queue order) until the queue has nothing due, `maxBatchItems` items have run, or `maxBatchMs` milliseconds have elapsed.
- Any due work still remaining after the budget is posted with `setTimeout(0)`, yielding to timers and rendering.
- Delayed items wait with `setTimeout` until their due time.
- A reaction that is already queued keeps its place in line when triggered again with the same or later time.

## Current and default scheduler

- **`Scheduler.current`:** the scheduler whose turn is currently running, or `null` between turns.
- **`Scheduler.default`:** optional fallback scheduler used by `new Reactor()` when no scheduler is passed and no turn is running. Fluorine never sets this itself.
- **`Scheduler.now()`** and **`scheduler.now()`:** current monotonic time in milliseconds.

## Queuing and synchronous calls

### `queue`

```js
scheduler.queue(() => console.log("next turn"));
scheduler.queue(500, () => console.log("after 500 ms"));

reactor.queue(() => console.log("via reactor"));
reactor.queue(500, () => console.log("delayed via reactor"));
```

`queue` never runs the action inline. A `null` or `undefined` action does nothing. On a disposed reactor, or after shutdown has begun, the action is dropped.

### `run`

```js
const value = scheduler.run(() => computeSomething());
```

`scheduler.run(action)` runs `action` synchronously when this scheduler's turn is running or when no scheduler turn is running, setting `Scheduler.current` for the duration and returning the result. Exceptions propagate directly to the caller and are not passed to `Reactive.unhandledException`. Calling `run` while another scheduler's turn is active throws `ReactiveException`.

## Timed runs

Delays in JavaScript Fluorine are numbers of milliseconds (non-negative finite numbers; negative, `NaN`, or `Infinity` throw `ReactiveException`).

### Permissive: `Reaction.runAfter(delayMs)` and `reaction.trigger(delayMs)`

Queues another run `delayMs` milliseconds from now (default `0`). An earlier trigger — such as a register write — still runs the reaction sooner.

```js
reactor.add(() => {
  if (!running.value) return;
  step();
  Reaction.runAfter(16); // run again in ~16 ms while running is true
});
```

When `running.value` flips to `false`, the reaction stops calling `runAfter` and no timer remains active. When `running.value` flips back to `true`, the subscription wakes the reaction automatically.

### Prohibitive: `Reaction.runNotBefore(delayMs)` and `reaction.suspend(delayMs)`

Holds the reaction back for `delayMs` milliseconds without queuing a run. Any trigger during the hold is remembered and runs once the hold expires. A longer hold already in place is kept.

```js
reactor.add(() => {
  const query = search.value;
  fetchResults(query);
  Reaction.runNotBefore(500); // wait at least 500 ms before running again
});
```

Calling `Reaction.runAfter` or `Reaction.runNotBefore` outside a reaction does nothing (though `Reaction.runNotBefore()` with `null` or `undefined` throws `ReactiveException`).

## Shutting down

```js
scheduler.shutdown();
await scheduler.finished;
```

- `scheduler.shutdown()` requests shutdown and returns immediately. `scheduler.isFinishing` becomes `true`.
- Any turn already running finishes; queued work does not run.
- All reactors attached to the scheduler are disposed, `scheduler.isFinished` becomes `true`, and `scheduler.finished` resolves.
- Calling `shutdown()` a second time does nothing.

To shut down every active scheduler at once:

```js
await Reactive.shutdown();
```

`Reactive.shutdown()` requests shutdown on every registered scheduler and returns a promise that resolves once every scheduler except the currently executing one has finished (the current scheduler finishes as soon as its turn returns).

[← Reactors, reactions and pausing](reactors-and-reactions.md) · [Topics](../index.md) · [Errors and testing with FakeClock →](errors-and-testing.md)
