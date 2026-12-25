[← Overview and first reaction](index.md) · [Topics](../index.md) · [Reactors, reactions and pausing →](reactors-and-reactions.md)

# 2. Registers, signals and ReactiveObject

A `Register` holds one value and tracks the reactions that have read it. A `Signal` tracks reactions without storing a value. `unwrap` and `ReactiveObject` let you read and write register fields on an object without writing `.value`.

## Creating and using a Register

```js
import { Register } from "./src/index.js";

const count = new Register(0);
const title = new Register("Notes", { name: "title" });
```

Construction stores the initial value and triggers nothing. Creating a register does not need a scheduler.

- **`register.value` (get):** returns the current value. Inside a recording reaction, this subscribes the reaction to the register.
- **`register.value = newValue` (set):** stores `newValue` when it differs from the current value and queues subscribed reactions. Records no read.
- **`register.setValue(newValue)`:** same as assigning `value`, and returns `true` when the value was stored or `false` when it was equal.
- **`register.exchange(newValue)`:** writes `newValue` without recording a read, and returns `{ changed, oldValue }` whether or not the value changed.

```js
const { changed, oldValue } = count.exchange(1);
// changed === true, oldValue === 0
```

## Equality: what counts as a change

By default, `Register` compares values with `Object.is`:

- `NaN` equals `NaN` (writing `NaN` over `NaN` triggers nothing).
- `-0` and `0` are distinct.
- `null`, `undefined`, and `""` are three distinct values.
- Two objects are equal only when they are the same reference.

Pass an `equals` function in the options object for custom equality:

```js
const point = new Register(
  { x: 0, y: 0 },
  { equals: (a, b) => a.x === b.x && a.y === b.y },
);
```

Passing a non-function as `equals` throws `ReactiveException`. On a write, `equals(newValue, currentValue)` runs first; if it throws, nothing is stored and nothing is triggered. If it returns `true`, nothing is stored and nothing is triggered.

## Signal: dependencies without a value

`Signal` is the base class of `Register`. Use it when you want to build your own reactive source or notify readers of an external change without storing a value inside Fluorine:

```js
import { Signal } from "./src/index.js";

const resized = new Signal("resized");

// Inside a reaction:
resized.recordRead();

// When the external event happens:
resized.triggerReactions();
```

- `recordRead()` subscribes the running, recording reaction. Outside a reaction, or while recording is paused, it does nothing.
- `triggerReactions()` queues every subscribed reaction on its scheduler. Nothing runs inline.

## unwrap and ReactiveObject

Writing `.value` on every field of a model class gets repetitive. `unwrap(obj)` returns a `Proxy` around `obj` where every plain `Register` property reads and writes directly as an ordinary property.

```js
import { Register, unwrap } from "./src/index.js";

const person = unwrap({
  first: new Register("Ada"),
  last: new Register("Lovelace"),
});

person.first = "Augusta";   // writes the register
console.log(person.first);  // reads the register (and subscribes inside a reaction)
```

For classes, extend `ReactiveObject`. Its constructor returns `unwrap(this)`, so fields assigned after `super()` live on the instance, methods see the proxy as `this`, and `instanceof` keeps working for both the subclass and `ReactiveObject`:

```js
import { ReactiveObject, Register } from "./src/index.js";

class Ball extends ReactiveObject {
  constructor(x, y, vx = 0, vy = 0) {
    super();
    this.x = new Register(x, { name: "x" });
    this.y = new Register(y, { name: "y" });
    this.vx = vx;  // plain data: not reactive
    this.vy = vy;
  }
}

const ball = new Ball(10, 20);
ball instanceof Ball;           // true
ball instanceof ReactiveObject; // true
ball.x = 30;                    // writes the x register
```

Only plain `Register` instances (`value.constructor === Register`) are unwrapped. Plain fields, methods, `Signal` instances, and reactive collections are returned as they are. Passing a non-object to `unwrap` throws `TypeError`.

[← Overview and first reaction](index.md) · [Topics](../index.md) · [Reactors, reactions and pausing →](reactors-and-reactions.md)
