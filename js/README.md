# Fluorine for JavaScript

A zero-dependency port of the [Fluorine](../README.md) reactive library. State lives in registers. A reaction does not declare what it reads: every register it touches while it runs becomes a dependency, and a later change queues the reaction again. The dependencies are recorded again on every run.

Reactions run on a scheduler, after the current turn, one at a time. This build is single-threaded. It uses `queueMicrotask` for work that is already due and `setTimeout` for delays. One turn drains due items in a batch, up to 64 items or about 8 ms, and only then yields with `setTimeout(0)`. There are no packages to install and no build step.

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

## Reactive collections

All ten reactive collections from the C# library are included:

- **`ReactiveList`** (picture: `ListVersion`) — variable-length sequence with per-index and per-element presence subscriptions.
- **`ReactiveArray`** (picture: `ArrayVersion`) — fixed-length sequence with per-index and per-element presence subscriptions.
- **`ReactiveQueue`** — reactive FIFO queue / deque (`enqueue`, `dequeue`, `peek`, `pushFront`, `popBack`, `count`, `clear`).
- **`ReactiveSet`** (picture: `SetVersion`) — insertion-ordered (or optionally `compare`-sorted) set with per-element `contains` subscriptions, `set`, `apply`, and `diff`.
- **`ReactiveSortedSet`** (picture: `SortedSetVersion`) — always-sorted set backed by a persistent B+ tree (`compare` order, structural sharing, O(changed) `diff`).
- **`ReactiveHashedSet`** (picture: `HashedSetVersion`) — hashed set backed by a persistent 32-way hash trie (`equals`/`hash`, structural sharing, O(changed) `diff`).
- **`ReactiveDictionary`** (picture: `DictionaryVersion`) — key-value map with per-key presence (`containsKey`) and value (`tryGetValue`/`get`) subscriptions, `set`/`setValue`/`exchange`/`add`/`remove`/`apply`, and `diff`.
- **`ReactiveSortedDictionary`** (picture: `SortedDictionaryVersion`) — always-sorted dictionary backed by a persistent B+ tree.
- **`ReactiveHashedDictionary`** (picture: `HashedDictionaryVersion`) — hashed dictionary backed by a persistent 32-way hash trie.
- **`ReactiveMultiDictionary`** (picture: `MultiDictVersion`) — key-to-multiple-values map with per-key and per-pair subscriptions.

### Reactive lists

`ReactiveList` is a variable-length sequence and a register for the whole list. `value` is a frozen `ListVersion`, a picture of the element references at that moment. Reading `value`, `count`, `indexOf`, or walking the list with `for...of` subscribes to every change of that picture. `get(index)` and `at(index)` subscribe to that position only. The watch follows the index: an insert or a removal notifies a watched index at or after the edit only when the value there now differs. `contains(item)` subscribes to whether that value occurs. It runs again when the number of matches goes from zero to one or from one to zero, including when `clear` removes the last one.

An equal `set` stores nothing and notifies nobody. Equality is `Object.is` unless you pass `equals`, so `NaN` matches `NaN` and `-0` does not match `0`. Writes do not subscribe. Reactions run later, on the scheduler.

A negative index throws and records nothing. An index past the end records that position and then throws `RangeError`, so a later write that fills it runs the reaction. `null` passed as the initial items throws. Construction itself notifies nobody.

Reading a picture records nothing. `picture.diff(previous)` lists the index changes from `previous` to this picture, in index order: `updated` where both have the index and the values differ, `added` past the older length, and `removed` past the newer length. An insert in the middle shows up as `updated` at the shifted indexes and `added` at the new tail. `null` or `undefined` counts as an empty previous picture.

```js
const lines = new ReactiveList(["a", "c"]);

reactor.add(() => {
  const head = lines.count > 0 ? lines.get(0) : "(empty)";
  console.log(head);
});

lines.insert(0, "z"); // position 0 changed, so the reaction runs again
```

## Objects without `.value`

`unwrap(obj)` returns a proxy of `obj`. A property that holds a plain `Register` then reads and writes like an ordinary property: reading `ball.x` returns the register's value and subscribes the running reaction, and writing `ball.x = 5` stores 5 in the register and queues its readers when the value changed. An equal write stores nothing and triggers nothing. Other properties are left alone.

Only a plain `Register` is unwrapped. A reactive collection extends `Register`, but it is returned as the collection itself, so `obj.items.add(...)` and `obj.items.count` keep working instead of handing out a picture.

`ReactiveObject` is a base class that does the same for a class. Its constructor returns the unwrapped instance, so a subclass assigns its registers after `super()` and then uses the fields without `.value`, including inside its own methods.

```js
import { ReactiveObject, Register, unwrap } from "./src/index.js";

const person = unwrap({ name: new Register("Ada"), visits: 0 });
person.name = "Grace";   // writes the register
person.visits = 1;       // a plain field, not reactive

class Ball extends ReactiveObject {
  constructor(x, y) {
    super();
    this.x = new Register(x);
    this.y = new Register(y);
    this.vx = 0;         // plain data
  }
}

const ball = new Ball(10, 20);
ball.x += ball.vx;
```

## Waiting for a condition

`reactor.when(func, action)` waits until `func` returns true, then runs `action` once and discards the waiting reaction. The first check is queued on the reactor's scheduler, like `add`, so it never runs inline. While `func` is false, the registers it read stay dependencies, and a later change checks again. Once it is true, the waiting reaction is disposed before `action` runs, so later changes do not run `func` or `action` again. `action` runs with recording paused.

```js
const loaded = new Register(false);
const items = new Register(0);

reactor.when(() => loaded.value && items.value > 0, () => {
  console.log("ready");
});

loaded.value = true;   // still waiting
items.value = 3;       // "ready" is logged once, on the next turn
```

The waiting reaction belongs to the reactor. `reactor.dispose()` or `reactor.clear()` cancels a wait that has not fired yet. An exception from `func` or `action` is reported like any reaction exception; after a failing `func` the wait continues, after a failing `action` it is already discarded.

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
| `Reactor` | Owns reactions for one scheduler. `add`, `queue`, `computed`, `when`, `clear`, `dispose` |
| `Reaction` | `current`, `isRecording`, `pause`, `runAfter`, `runNotBefore`, `trigger`, `suspend`, `execute`, `dispose` |
| `Register` | A value. `value`, `setValue`, `exchange`, `recordRead`, `triggerReactions`. Equality is `Object.is` or a custom `equals` |
| `ReactiveList` | A variable-length sequence. `value` is a `ListVersion`. `count`, `get` / `at`, `set`, `contains`, `indexOf`, `add`, `insert`, `remove`, `removeAt`, `clear` |
| `ListVersion` | Immutable picture. `count`, `at` / `get`, `contains`, `indexOf`, iteration, `diff`. Reads record nothing |
| `ReactiveArray`, `ArrayVersion` | Fixed-length reactive array and its immutable picture |
| `ReactiveQueue` | Reactive FIFO queue / deque |
| `ReactiveSet`, `SetVersion` | Reactive set (insertion-ordered or `compare`-sorted) and its immutable picture |
| `ReactiveSortedSet`, `SortedSetVersion` | Persistent B+ tree sorted reactive set and its immutable picture |
| `ReactiveHashedSet`, `HashedSetVersion` | Persistent 32-way hash trie reactive set and its immutable picture |
| `ReactiveDictionary`, `DictionaryVersion` | Reactive dictionary with per-key presence and value subscriptions, and its picture |
| `ReactiveSortedDictionary`, `SortedDictionaryVersion` | Persistent B+ tree sorted reactive dictionary and its picture |
| `ReactiveHashedDictionary`, `HashedDictionaryVersion` | Persistent 32-way hash trie reactive dictionary and its picture |
| `ReactiveMultiDictionary`, `MultiDictVersion` | Reactive multi-valued dictionary and its immutable picture |
| `ChangeKind` | `added`, `removed`, and `updated`, the `kind` of a picture diff |
| `unwrap` | A proxy of an object. Plain `Register` properties read and write as their value. Collections are not unwrapped |
| `ReactiveObject` | Base class whose constructor returns `unwrap(this)`, so subclass register fields need no `.value` |
| `Signal` | No value. `recordRead` and `triggerReactions` |
| `Reactive` | `unhandledException` and `shutdown()`, which returns a promise |
| `ReactiveException` | A usage error thrown to the caller |
| `FakeClock`, `realClock` | Clocks the scheduler can use |

Queued work runs earliest due time first. Items with the same due time run in the order they were queued. A reaction that is already waiting is not queued again; a later trigger can only move that run earlier.

## Differences from the C# library

- One thread. Schedulers share the event loop and never run a turn inside another turn. `Scheduler.current` is set only while a turn or `execute` is running. It is not installed for the life of the page. Cross-thread glitches from the spec do not arise unless your own code reenters the clock.
- `scheduler.run` from inside another scheduler's turn throws. The thread cannot block and wait.
- Due work after your code is posted with `queueMicrotask`. One turn then runs due items in a batch, until nothing is due, 64 items have run, or about 8 ms have passed (`maxBatchItems` and `maxBatchMs` on the constructor). Work still due after that is posted with `setTimeout(0)`, so a reaction that keeps retriggering itself yields to timers and other tasks.
- Equality defaults to `Object.is`. `NaN` equals `NaN`, and `-0` does not equal `0`. Pass `equals` for value objects. There is no `object.Equals`.
- Delays are milliseconds, not `TimeSpan`.
- `Reactive.shutdown()` returns a promise. It does not wait for the scheduler whose turn is running.
- Reactors stay alive until `dispose` or shutdown. There is no weak `keepAlive: false`.
- Disposing a reaction drops its subscriptions immediately. A run that was already queued does not call the old function. Reads after `dispose` do not subscribe.
- A pause scope belongs to the run that created it. Disposing it after that run has ended does not affect a later reaction.
- `computed(..., true)` calls `dispose()` on a replaced value when that value has one.
- A promise returned by a lambda is not part of the run. A rejection is reported. Reads after an `await` are not recorded.
- All reactive collections (list, array, queue, set, sorted set, hashed set, dictionary, sorted dictionary, hashed dictionary, multi-dictionary) are in this port; sorted and hashed collections use persistent B+ trees and 32-way hash tries with structural sharing. No weak listeners, source generator, or UI bindings.
