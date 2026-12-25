[Topics](../index.md) · [Registers, signals and ReactiveObject →](registers.md)

# 1. Fluorine for JavaScript: overview and first reaction

Fluorine for JavaScript is a zero-dependency ES module port of Fluorine in the `js/` folder of this repository. There is no build step and no package to install. Node, browsers, and WebView2 can import it directly from `js/src/index.js`.

State lives in registers. A reaction does not declare what it reads: every register it touches while running becomes a dependency, and a later change queues the reaction again. Dependencies are recorded fresh on every run.

## Importing the library

```js
import { Scheduler, Reactor, Register } from "./src/index.js";
```

## Your first reaction (Node)

```js
import { Scheduler, Reactor, Register } from "./src/index.js";

const scheduler = new Scheduler("main");
Scheduler.default = scheduler;

const first = new Register("Ada");
const last = new Register("Lovelace");
const reactor = new Reactor();

reactor.add("full name", () => {
  console.log(first.value === "" ? "Must have a first name" : `${first.value} ${last.value}`);
});

first.value = "Augusta";
last.value = "Byron";
```

Output:

```
Augusta Byron
```

Both writes happen in the same JavaScript turn, before the first microtask runs, so the reaction runs once with the latest values. If you wait a turn before writing:

```js
queueMicrotask(() => {
  first.value = "Augusta";
  last.value = "Byron";
});
```

Output:

```
Ada Lovelace
Augusta Byron
```

## In a browser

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

## How the JavaScript port works

- **Single-threaded event loop.** Reactions run one at a time on a `Scheduler`, never inline during a write. Work that is already due is posted with `queueMicrotask`, and delayed work waits with `setTimeout`.
- **Bounded turns.** One scheduler turn drains due items in a batch (up to 64 items or 8 ms by default) and yields with `setTimeout(0)` if more due work remains, so a self-triggering reaction does not starve timers or browser rendering.
- **Explicit disposal.** Dropping a `Reactor` does not stop its reactions. Call `reactor.dispose()`, `reaction.dispose()`, or `scheduler.shutdown()` when work should stop.

## What is exported

| Area | Exports |
| --- | --- |
| Registers & proxies | `Signal`, `Register`, `unwrap`, `ReactiveObject` |
| Scheduling & reactions | `Scheduler`, `Reactor`, `Reaction`, `Reactive`, `ReactiveException` |
| Clocks | `realClock`, `FakeClock` |
| Collections | `ReactiveArray` (`ArrayVersion`), `ReactiveList` (`ListVersion`, `ChangeKind`), `ReactiveQueue`, `ReactiveSet` (`SetVersion`), `ReactiveSortedSet` (`SortedSetVersion`), `ReactiveHashedSet` (`HashedSetVersion`), `ReactiveDictionary` (`DictionaryVersion`), `ReactiveSortedDictionary` (`SortedDictionaryVersion`), `ReactiveHashedDictionary` (`HashedDictionaryVersion`), `ReactiveMultiDictionary` (`MultiDictVersion`) |

[Topics](../index.md) · [Registers, signals and ReactiveObject →](registers.md)
