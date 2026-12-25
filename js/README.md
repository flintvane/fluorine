# Fluorine for JavaScript

A zero-dependency port of the [Fluorine](../README.md) reactive library. State lives in registers. A reaction does not declare what it reads: every register it touches while it runs becomes a dependency, and a later change queues the reaction again. The dependencies are recorded again on every run.

Reactions run on a scheduler, after the current turn, one at a time. This build is single-threaded. It uses `queueMicrotask` for work that is already due and `setTimeout` for delays. There are no packages to install and no build step.

## Install

The library is the `js/` folder of this repository. Node, a browser, and WebView2 can all import it as an ES module.

```js
import { Scheduler, Reactor, Register } from "./src/index.js";
```

## Node

```js
import { Scheduler, Reactor, Register } from "./src/index.js";

const scheduler = new Scheduler("main");
Scheduler.default = scheduler;

const first = new Register("Ada");
const last = new Register("Lovelace");
const reactor = new Reactor();

reactor.add(() => {
  console.log(`${first.value} ${last.value}`);
});

first.value = "Augusta";
last.value = "Byron";

// The reaction runs on a microtask, after this turn.
```

`Scheduler.default` and `Scheduler.Default` are the same fallback. A reactor uses `Scheduler.current` when it is created during a scheduler turn, and that fallback otherwise.

## Browser

```html
<script type="module">
  import { Scheduler, Reactor, Register } from "./src/index.js";

  const scheduler = new Scheduler("ui");
  const name = new Register("Ada");
  const reactor = new Reactor(scheduler);
  const label = document.querySelector("#label");

  reactor.add(() => {
    label.textContent = name.value;
  });

  name.value = "Grace";
</script>
```

## Pause, delay, and disposal

```js
import { Reaction, Register, Scheduler, Reactor } from "./src/index.js";

const scheduler = new Scheduler("main");
const reactor = new Reactor(scheduler);
const title = new Register("Notes");
const draft = new Register("");

reactor.add(() => {
  const text = title.value;                 // subscribed
  Reaction.pause(() => applyToDom(text));   // reads in here are not subscribed
  Reaction.runAfter(1000);                  // run again in one second, sooner if title changes
});

reactor.dispose();   // stop every reaction of this reactor
scheduler.shutdown();
```

`Reaction.runNotBefore(ms)` holds the running reaction back. A trigger during the hold still counts, and the reaction runs once the hold ends. `reaction.trigger(ms)` and `reaction.suspend(ms)` do the same to a reaction you already have. Time is a number of milliseconds.

Dispose a reaction or its reactor when it should stop. This port does not collect reactions for you.

## A derived value

```js
const count = new Register(0);
const empty = new Register(true);

reactor.computed(empty, () => count.value === 0);
```

Readers of `empty` run when the result changes, not on every change of `count`.

## Errors

An exception from a reaction or from a queued action is reported and the scheduler continues.

```js
import { Reactive } from "./src/index.js";

Reactive.unhandledException = (error) => {
  console.error(error);
};
```

Creating a reactor with no scheduler throws `ReactiveException`. That exception is for the caller and is not reported.

## Tests and a fake clock

```pwsh
cd js
node --test
```

Pass a `FakeClock` to run timers without waiting:

```js
import { FakeClock, Reaction, Reactor, Register, Scheduler } from "./src/index.js";

const clock = new FakeClock();
const scheduler = new Scheduler({ name: "test", clock });
const reactor = new Reactor(scheduler);
const count = new Register(0);
let runs = 0;

reactor.add(() => {
  runs++;
  count.value;
  Reaction.runAfter(1000);
});

clock.drain();      // the first run
clock.advance(1000); // the delayed run
```

`clock.flush()` runs microtasks only. `clock.drain()` also runs timers that are already due. `clock.advance(ms)` moves the clock forward.

## Exported API

| Export | Role |
| --- | --- |
| `Scheduler` | One queue. `current`, `default` / `Default`, `now()`, `setClock`, `queue`, `run`, `execute`, `shutdown`, `finished` |
| `Reactor` | Owns reactions for one scheduler. `add`, `queue`, `computed`, `clear`, `dispose` |
| `Reaction` | `current`, `isRecording`, `pause`, `runAfter`, `runNotBefore`, `trigger`, `suspend`, `execute`, `dispose` |
| `Register` | A value. `value`, `setValue`, `exchange`, `recordRead`, `triggerReactions`. Equality is `Object.is` or a custom `equals` |
| `Signal` | No value. `recordRead` and `triggerReactions` |
| `Reactive` | `unhandledException` and `shutdown()`, which returns a promise |
| `ReactiveException` | A usage error thrown to the caller |
| `FakeClock`, `realClock` | Clocks the scheduler can use |

Queued work runs earliest due time first. Items with the same due time run in the order they were queued. A reaction that is already waiting is not queued again; a later trigger can only move that run earlier.

## Differences from the C# library

- One thread. Schedulers share the event loop and never run a turn inside another turn. `Scheduler.current` is set only while a turn or `execute` is running. It is not installed for the life of the page. Cross-thread glitches from the spec do not arise unless your own code reenters the clock.
- `scheduler.run` from inside another scheduler's turn throws. The thread cannot block and wait.
- The first due item after your code is posted with `queueMicrotask`. The item after that is posted with `setTimeout(0)`, so a reaction that keeps retriggering itself yields to timers and other tasks.
- Equality defaults to `Object.is`. `NaN` equals `NaN`, and `-0` does not equal `0`. Pass `equals` for value objects. There is no `object.Equals`.
- Delays are milliseconds, not `TimeSpan`.
- `Reactive.shutdown()` returns a promise. It does not wait for the scheduler whose turn is running.
- Reactors stay alive until `dispose` or shutdown. There is no weak `keepAlive: false`.
- Disposing a reaction drops its subscriptions immediately. A run that was already queued does not call the old function. Reads after `dispose` do not subscribe.
- A pause scope belongs to the run that created it. Disposing it after that run has ended does not affect a later reaction.
- `computed(..., true)` calls `dispose()` on a replaced value when that value has one.
- A promise returned by a lambda is not part of the run. A rejection is reported. Reads after an `await` are not recorded.
- No reactive collections, weak listeners, source generator, or UI bindings.
