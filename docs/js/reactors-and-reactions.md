[← Registers, signals and ReactiveObject](registers.md) · [Topics](../index.md) · [Schedulers, timed runs and shutdown →](schedulers-and-timing.md)

# 3. Reactors, reactions and pausing

A `Reactor` owns a group of reactions and binds them to one `Scheduler`. A `Reaction` is a function whose reads are recorded so it runs again whenever any of its dependencies change.

## Creating a Reactor

```js
import { Scheduler, Reactor } from "./src/index.js";

const scheduler = new Scheduler("main");
const reactor = new Reactor(scheduler);
```

When you omit the argument (`new Reactor()`), the reactor uses `Scheduler.current` if a scheduler turn is running, and otherwise falls back to `Scheduler.default`. When you pass `null` or `undefined` explicitly, it falls back to `Scheduler.default`. If no scheduler is available, or the value is not a `Scheduler`, the constructor throws `ReactiveException`.

If the scheduler is already shutting down when the reactor is created, the reactor starts in the disposed state (`reactor.disposed === true`) and creates no reactions.

## Adding reactions

```js
const rx = reactor.add(() => {
  console.log(count.value);
});

const named = reactor.add("logger", () => {
  console.log(count.value);
});
```

- `add` queues the reaction's first run on the reactor's scheduler. The first run is never inline.
- Dependencies are recorded dynamically on each run. A register that was read on an earlier run but skipped on the latest run is unsubscribed when that run finishes.
- Multiple writes to the same or different dependencies before the reaction runs coalesce into one queued run.
- On a disposed reactor, or once its scheduler is shutting down, `add` returns `null` and creates nothing.
- Passing `null` as the function creates a reaction with an empty function.

## Computed values

`reactor.computed(register, fn, disposeOld = false)` adds a reaction that keeps `register` equal to the return value of `fn()`:

```js
const count = new Register(0);
const isEmpty = new Register(true);

reactor.computed(isEmpty, () => count.value === 0);
```

- Readers of `isEmpty` run only when `fn()` returns a value that differs from the current value under `isEmpty`'s equality function.
- When `disposeOld` is `true`, any replaced value that has a `dispose()` method is disposed after the new value is stored.
- Passing something other than a `Register` as the first argument throws `ReactiveException`.

## Disposing reactions and reactors

JavaScript Fluorine does not use weak references or automatic collection of reactions. Dispose a reaction or its reactor when it should stop:

```js
rx.dispose();        // stops one reaction and removes it from its reactor
reactor.clear();     // disposes every reaction; the reactor stays usable
reactor.dispose();   // disposes every reaction and detaches from the scheduler
```

Disposing twice does nothing. Once disposed, `reaction.disposed` or `reactor.disposed` is `true`, subscriptions are dropped immediately, and any queued run no longer calls user code.

## Reaction state and inline execution

- **`Reaction.current`:** the reaction running on the current turn (paused or not), or `null` when none is running.
- **`Reaction.isRecording`:** `true` when a reaction is running and recording reads; `false` outside a reaction or while paused.
- **`reaction.execute()`:** runs the reaction inline on the caller's stack and returns when that run finishes. Allowed when its scheduler's turn is running or when no scheduler turn is running. Refused with `ReactiveException` while a reaction is recording or while another scheduler's turn is running. After shutdown has begun, `execute()` does nothing. Any pending scheduled run or suspension is cleared before the inline run.

## Pausing: reads that do not subscribe

Use `Reaction.pause` when a reaction needs to read a register without subscribing to it.

### Callback form

```js
reactor.add(() => {
  const text = title.value;                           // subscribed
  const prefix = Reaction.pause(() => tag.value);     // not subscribed
  render(`${prefix}: ${text}`);
});
```

`Reaction.pause(fn)` pauses recording, calls `fn()`, returns its result, and resumes recording in a `finally` block even if `fn` throws. Outside a reaction it simply calls `fn()`.

### Scope form

Called with no arguments, `Reaction.pause()` pauses recording and returns a scope object with `dispose()` and `[Symbol.dispose]()`:

```js
reactor.add(() => {
  const scope = Reaction.pause();
  try {
    const snapshot = tag.value; // not subscribed
  } finally {
    scope.dispose();
  }
});
```

In runtimes that support `using`, the scope works directly with `using _ = Reaction.pause();`.

- Pauses nest cleanly: an inner pause while already paused returns a no-op scope.
- Disposing a scope a second time does nothing.
- Disposing a scope after its reaction run has already ended does not affect any later reaction.

[← Registers, signals and ReactiveObject](registers.md) · [Topics](../index.md) · [Schedulers, timed runs and shutdown →](schedulers-and-timing.md)
