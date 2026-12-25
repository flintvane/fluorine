import { ambient } from "./ambient.js";
import { realClock } from "./clock.js";
import { ReactiveException } from "./errors.js";
import { Reactive, safeInvoke } from "./reactive.js";
import { registerScheduler, unregisterScheduler } from "./registry.js";
import { normalizeDelay, Timing, TimingChange } from "./timing.js";

/**
 * @param {{ due: number, sequence: number }} a
 * @param {{ due: number, sequence: number }} b
 * @returns {number}
 */
function compareQueued(a, b) {
  if (a === b) return 0;
  if (b == null) return 1;
  if (a.due < b.due) return -1;
  if (a.due > b.due) return 1;
  if (a.sequence < b.sequence) return -1;
  if (a.sequence > b.sequence) return 1;
  return 0;
}

let defaultScheduler = null;

/**
 * Runs reactions and queued actions one at a time on the JavaScript event loop.
 *
 * Work that is already due is posted with `queueMicrotask`, so the current turn
 * finishes first. A turn then drains further due items in a batch, until the
 * queue has nothing due, the turn has run `maxBatchItems` items (64 by default),
 * or `maxBatchMs` milliseconds have passed (8 by default). Whatever is still due
 * after that is posted with `setTimeout(0)`, so a reaction that retriggers itself
 * cannot starve timers or other macrotasks. The item cap matters on a clock that
 * does not move during synchronous code, such as `FakeClock`. A delayed item
 * waits with `setTimeout` until its due time.
 *
 * Items are ordered by due time, then by the order they were queued. There is no
 * separate priority. A reaction that is already queued keeps its place.
 */
export class Scheduler {
  /**
   * The scheduler whose turn is running, or null between turns.
   * JavaScript has one thread, so this is not pinned for the life of the page.
   * Outside a turn, pass a scheduler to the reactor or set {@link Scheduler.default}.
   * @returns {Scheduler | null}
   */
  static get current() {
    return ambient.current;
  }

  /**
   * Fallback scheduler used when a reactor is created with no scheduler and no turn
   * is running. Fluorine never sets this itself. `Scheduler.default` and
   * `Scheduler.Default` are the same slot.
   * @returns {Scheduler | null}
   */
  static get default() {
    return defaultScheduler;
  }

  /** @param {Scheduler | null} value */
  static set default(value) {
    defaultScheduler = value;
  }

  /** @returns {Scheduler | null} */
  static get Default() {
    return defaultScheduler;
  }

  /** @param {Scheduler | null} value */
  static set Default(value) {
    defaultScheduler = value;
  }

  /**
   * Clock used by schedulers that are not given one, and by {@link Scheduler.now}.
   * Set a {@link import("./clock.js").FakeClock} here, or pass `clock` to the constructor.
   * @type {import("./clock.js").realClock | import("./clock.js").FakeClock | null}
   */
  static clock = null;

  /**
   * @param {import("./clock.js").realClock | import("./clock.js").FakeClock | null} clock
   */
  static setClock(clock) {
    Scheduler.clock = clock ?? null;
  }

  /** Time on the default clock, in monotonic milliseconds. */
  static now() {
    const clock = Scheduler.clock ?? realClock;
    return clock.now();
  }

  /**
   * @param {string | { name?: string, clock?: import("./clock.js").realClock | import("./clock.js").FakeClock, maxBatchMs?: number, maxBatchItems?: number }} [options]
   * `maxBatchMs` (default 8) and `maxBatchItems` (default 64) bound how much due work one turn runs before yielding.
   */
  constructor(options) {
    let name;
    let clock;
    let maxBatchMs = 8;
    let maxBatchItems = 64;
    if (typeof options === "string") {
      name = options;
    } else if (options != null) {
      name = options.name;
      clock = options.clock;
      if (options.maxBatchMs != null) {
        if (typeof options.maxBatchMs !== "number" || !Number.isFinite(options.maxBatchMs) || options.maxBatchMs < 0) {
          throw new ReactiveException("maxBatchMs must be a non-negative finite number");
        }
        maxBatchMs = options.maxBatchMs;
      }
      if (options.maxBatchItems != null) {
        if (!Number.isInteger(options.maxBatchItems) || options.maxBatchItems < 1) {
          throw new ReactiveException("maxBatchItems must be a positive integer");
        }
        maxBatchItems = options.maxBatchItems;
      }
    }
    if (name != null && (typeof name !== "string" || name.trim() === "")) {
      throw new ReactiveException("name cannot be empty");
    }
    /** @type {string | undefined} */
    this.name = name;
    this._clock = clock ?? Scheduler.clock ?? realClock;
    this._maxBatchMs = maxBatchMs;
    this._maxBatchItems = maxBatchItems;
    this._finishing = false;
    this._finished = false;
    this._completed = false;
    this._running = false;
    /** @type {null | "micro" | "timer"} */
    this._posted = null;
    /** @type {any} */
    this._timer = null;
    /** @type {number | null} */
    this._timerDue = null;
    /** @type {Array<{ due: number, sequence: number, heapIndex: number }>} */
    this._heap = [];
    this._nextSequence = 0;
    /** @type {Set<import("./reactor.js").Reactor>} */
    this._reactors = new Set();
    /** @type {Set<object>} */
    this._outers = new Set();
    /** @type {import("./reaction.js").Reaction | null} */
    this._currentReaction = null;
    /** @type {import("./reaction.js").Reaction | null} */
    this._recording = null;
    /** @type {() => void} */
    this._resolveFinished = () => {};
    this.finished = new Promise((resolve) => {
      this._resolveFinished = resolve;
    });
    registerScheduler(this);
  }

  /** @returns {string} */
  toString() {
    return this.name ?? "Scheduler";
  }

  /** Time on this scheduler's clock, in monotonic milliseconds. */
  now() {
    return this._clock.now();
  }

  /** True once {@link Scheduler#shutdown} has been requested. */
  get isFinishing() {
    return this._finishing;
  }

  /** True once shutdown has disposed this scheduler's reactors. */
  get isFinished() {
    return this._finished;
  }

  /** The reaction running on this scheduler, paused or not. */
  get currentReaction() {
    return this._currentReaction;
  }

  /** The reaction that reads are attributed to, or null while paused. */
  get recording() {
    return this._recording;
  }

  /**
   * @param {import("./reactor.js").Reactor} reactor
   * @returns {boolean}
   */
  tryAddReactor(reactor) {
    if (this._finishing) return false;
    this._reactors.add(reactor);
    return true;
  }

  /** @param {import("./reactor.js").Reactor} reactor */
  removeReactor(reactor) {
    this._reactors.delete(reactor);
  }

  /**
   * Places `action` on this scheduler. With a delay, it waits that many milliseconds.
   * A null action does nothing. After shutdown has begun, the action is dropped.
   * Never runs the action inline.
   * @param {number | (() => void) | null | undefined} delay
   * @param {(() => void) | null | undefined} [action]
   */
  queue(delay, action) {
    if (typeof delay === "function") {
      action = delay;
      delay = 0;
    } else if (arguments.length < 2) {
      return;
    }
    if (action == null) return;
    if (typeof action !== "function") {
      throw new TypeError("queue expects a function");
    }
    const ms = normalizeDelay(delay);
    if (this._finishing) return;
    this._heapPush({
      isReaction: false,
      action,
      due: this.now() + ms,
      sequence: ++this._nextSequence,
      heapIndex: -1,
    });
    this._ensurePump(this._running);
  }

  /**
   * Runs `action` now when this scheduler's turn is running, or when no turn is running.
   * An exception from the action reaches the caller and is not logged.
   * Refused while another scheduler's turn is running, because this thread cannot wait.
   * @template T
   * @param {(() => T) | null | undefined} action
   * @returns {T | undefined}
   */
  run(action) {
    if (action == null) return undefined;
    if (typeof action !== "function") {
      throw new TypeError("run expects a function");
    }
    if (ambient.current != null && ambient.current !== this) {
      throw new ReactiveException(
        "Cannot synchronously run on a scheduler while another scheduler is current",
      );
    }
    const previous = ambient.current;
    ambient.current = this;
    try {
      return action();
    } finally {
      ambient.current = previous;
    }
  }

  /**
   * Runs `reaction` inline. See {@link import("./reaction.js").Reaction#execute}.
   * @param {import("./reaction.js").Reaction} reaction
   */
  execute(reaction) {
    if (this._finishing) return;
    if (ambient.current != null && ambient.current !== this) {
      throw new ReactiveException("Execute can only be performed on the correct thread");
    }
    if (this._recording != null) {
      throw new ReactiveException("Cannot execute a reaction when another one is running");
    }
    const previous = ambient.current;
    ambient.current = this;
    const beforeReaction = this._currentReaction;
    let added = false;
    if (beforeReaction != null && !this._outers.has(beforeReaction)) {
      this._outers.add(beforeReaction);
      added = true;
    }
    const beforeRecording = this._recording;
    try {
      const already = this._outers.has(reaction);
      if (!already) this.requeue(reaction, TimingChange.unschedule());
      reaction.nestedRun(already);
    } finally {
      this._currentReaction = beforeReaction;
      this._recording = beforeRecording;
      if (added) this._outers.delete(beforeReaction);
      ambient.current = previous;
    }
  }

  /**
   * @returns {{ dispose(): void, [Symbol.dispose](): void } | null}
   */
  pauseRecording() {
    if (this._recording == null) return null;
    const reaction = this._currentReaction;
    const generation = reaction._generation;
    let used = false;
    this._recording = null;
    const dispose = () => {
      if (used) return;
      used = true;
      this._continueRecording(reaction, generation);
    };
    return { dispose, [Symbol.dispose]: dispose };
  }

  /**
   * @param {import("./reaction.js").Reaction} reaction
   * @param {number} generation
   */
  _continueRecording(reaction, generation) {
    if (this._currentReaction !== reaction) return;
    if (reaction._generation !== generation) return;
    if (this._recording != null) {
      throw new ReactiveException("Cannot continue a reaction on top of an already recording one");
    }
    this._recording = this._currentReaction;
  }

  /**
   * Applies a timing change and moves `reaction` in the queue.
   * Never runs the reaction. After shutdown has begun, the change is ignored.
   * @param {import("./reaction.js").Reaction} reaction
   * @param {TimingChange} change
   */
  requeue(reaction, change) {
    if (this._finishing) return;
    if (reaction._disposed && change.merge) return;

    const oldTiming = reaction._timing;
    const newTiming = oldTiming.apply(change);
    const wasQueued = oldTiming.queued;
    const nowQueued = newTiming.queued;

    if (!wasQueued && !nowQueued) {
      reaction._timing = newTiming;
      reaction.due = newTiming.effectiveStart;
      return;
    }

    const oldDue = reaction.due;
    if (!wasQueued) reaction.sequence = ++this._nextSequence;
    reaction._timing = newTiming;
    reaction.due = newTiming.effectiveStart;

    if (!nowQueued) {
      if (reaction.heapIndex >= 0) {
        this._heapRemoveAt(reaction.heapIndex);
        this._ensurePump(this._running);
      }
      return;
    }

    if (reaction.heapIndex < 0) {
      this._heapPush(reaction);
      this._ensurePump(this._running);
      return;
    }

    if (reaction.due !== oldDue) {
      this._heapFix(reaction.heapIndex);
      this._ensurePump(this._running);
    }
  }

  /**
   * Asks this scheduler to stop. Returns without waiting.
   * The turn that is already running finishes. Queued work does not run.
   * Reactors that are still alive are then disposed. A second call does nothing.
   */
  shutdown() {
    if (this._finishing) return;
    this._finishing = true;
    if (this._running) {
      this._cancelTimer();
      return;
    }
    if (this._posted === "micro") {
      this._cancelTimer();
      return;
    }
    this._cancelTimer();
    this._posted = "micro";
    this._clock.queueMicrotask(() => this._onPosted());
  }

  _onPosted() {
    this._timer = null;
    this._timerDue = null;
    this._posted = null;
    this._pump();
  }

  _pump() {
    if (this._finishing) {
      this._finishShutdown();
      return;
    }
    const started = this.now();
    let ran = 0;
    this._running = true;
    const previous = ambient.current;
    ambient.current = this;
    try {
      while (!this._finishing) {
        if (ran >= this._maxBatchItems) break;
        if (ran > 0 && this.now() - started >= this._maxBatchMs) break;
        const item = this._dequeue(this.now());
        if (item == null) break;
        this._runObject(item);
        ran++;
      }
    } finally {
      ambient.current = previous;
      this._running = false;
      if (this._finishing) {
        this._finishShutdown();
        return;
      }
      // Due work left by the item or time budget is posted with setTimeout(0).
      // A future item waits for its delay. An empty queue posts nothing.
      this._ensurePump(ran > 0);
    }
  }

  /** @param {any} item */
  _runObject(item) {
    if (item == null) return;
    if (item.isReaction) item.run();
    else safeInvoke(item.action);
  }

  /**
   * @param {boolean} fromInside
   */
  _ensurePump(fromInside) {
    if (this._finishing) return;
    if (this._posted === "micro") return;

    if (this._heap.length === 0) {
      this._cancelTimer();
      return;
    }

    const due = this._heap[0].due;
    const now = this.now();
    if (due <= now) {
      if (this._posted === "timer" && this._timerDue != null && this._timerDue <= now) return;
      this._cancelTimer();
      if (fromInside) {
        this._posted = "timer";
        this._timerDue = now;
        this._timer = this._clock.setTimeout(() => this._onPosted(), 0);
      } else {
        this._posted = "micro";
        this._clock.queueMicrotask(() => this._onPosted());
      }
      return;
    }

    if (this._posted === "timer" && this._timerDue === due) return;
    this._cancelTimer();
    this._posted = "timer";
    this._timerDue = due;
    this._timer = this._clock.setTimeout(() => this._onPosted(), due - now);
  }

  _cancelTimer() {
    if (this._timer != null) {
      this._clock.clearTimeout(this._timer);
      this._timer = null;
    }
    this._timerDue = null;
    if (this._posted === "timer") this._posted = null;
  }

  /**
   * @param {number} now
   */
  _dequeue(now) {
    if (this._heap.length === 0) return null;
    if (this._heap[0].due > now) return null;
    const item = this._heap[0];
    this._heapRemoveAt(0);
    if (item.isReaction) {
      item._timing = Timing.unscheduled();
      item.due = item._timing.effectiveStart;
    }
    return item;
  }

  _queueClear() {
    for (const item of this._heap) item.heapIndex = -1;
    this._heap.length = 0;
  }

  /** @param {any} item */
  _heapPush(item) {
    const heap = this._heap;
    heap.push(item);
    item.heapIndex = heap.length - 1;
    this._siftUp(item.heapIndex);
  }

  /** @param {number} index */
  _heapRemoveAt(index) {
    const heap = this._heap;
    const last = heap.length - 1;
    const removed = heap[index];
    removed.heapIndex = -1;
    if (index === last) {
      heap.pop();
      return;
    }
    const moved = heap.pop();
    heap[index] = moved;
    moved.heapIndex = index;
    this._heapFix(index);
  }

  /** @param {number} index */
  _heapFix(index) {
    const heap = this._heap;
    if (index > 0 && compareQueued(heap[index], heap[(index - 1) >> 1]) < 0) this._siftUp(index);
    else this._siftDown(index);
  }

  /** @param {number} index */
  _siftUp(index) {
    const heap = this._heap;
    const item = heap[index];
    while (index > 0) {
      const parent = (index - 1) >> 1;
      const parentItem = heap[parent];
      if (compareQueued(parentItem, item) <= 0) break;
      heap[index] = parentItem;
      parentItem.heapIndex = index;
      index = parent;
    }
    heap[index] = item;
    item.heapIndex = index;
  }

  /** @param {number} index */
  _siftDown(index) {
    const heap = this._heap;
    const count = heap.length;
    const item = heap[index];
    while (true) {
      const left = (index << 1) + 1;
      if (left >= count) break;
      let smallest = left;
      const right = left + 1;
      if (right < count && compareQueued(heap[right], heap[left]) < 0) smallest = right;
      if (compareQueued(item, heap[smallest]) <= 0) break;
      const child = heap[smallest];
      heap[index] = child;
      child.heapIndex = index;
      index = smallest;
    }
    heap[index] = item;
    item.heapIndex = index;
  }

  _finishShutdown() {
    if (this._completed) return;
    this._completed = true;
    this._finishing = true;
    this._cancelTimer();
    this._posted = null;
    try {
      this._queueClear();
      const reactors = [...this._reactors];
      this._reactors.clear();
      for (const reactor of reactors) {
        try {
          reactor.disposeFromShutdown();
        } catch (error) {
          Reactive.report(error);
        }
      }
    } catch (error) {
      Reactive.report(error);
    } finally {
      unregisterScheduler(this);
      if (ambient.current === this) ambient.current = null;
      this._finished = true;
      this._resolveFinished();
    }
  }
}
