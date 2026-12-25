import { ambient } from "./ambient.js";
import { Reactive } from "./reactive.js";
import { normalizeDelay, Timing, TimingChange } from "./timing.js";
import { ReactiveException } from "./errors.js";

const noopDispose = () => {};
const noopScope = { dispose: noopDispose, [Symbol.dispose]: noopDispose };

/**
 * Code that runs again when a register it read changes.
 * Create one with {@link import("./reactor.js").Reactor#add}. The function is fixed at creation.
 */
export class Reaction {
  /**
   * The reaction running on this turn, paused or not. Null when none is running.
   * @returns {Reaction | null}
   */
  static get current() {
    return ambient.current?.currentReaction ?? null;
  }

  /**
   * True when a read on this turn is recorded: a reaction is running and is not paused.
   * @returns {boolean}
   */
  static get isRecording() {
    return ambient.current?.recording != null;
  }

  /**
   * Runs `fn` without subscribing, or returns a scope whose `dispose` resumes recording.
   * Pauses nest. Outside a reaction this does nothing. A scope ends its pause once;
   * disposing it again does nothing. A scope from a run that has already ended does not
   * change a later reaction.
   * @template T
   * @param {(() => T) | undefined} [fn]
   * @returns {T | { dispose(): void }}
   */
  static pause(fn) {
    const scheduler = ambient.current;
    const token = scheduler ? scheduler.pauseRecording() : null;
    if (arguments.length === 0) return token ?? noopScope;
    if (typeof fn !== "function") {
      token?.dispose();
      throw new TypeError("pause expects a function");
    }
    try {
      return fn();
    } finally {
      token?.dispose();
    }
  }

  /**
   * Queues another run of the running reaction, `delayMs` from now.
   * An earlier trigger still runs it sooner. Does nothing outside a reaction.
   * @param {number} [delayMs]
   */
  static runAfter(delayMs = 0) {
    Reaction.current?.trigger(delayMs);
  }

  /**
   * Holds the running reaction back for `delayMs`. Does not queue a run.
   * A trigger during the hold is remembered and runs once the hold ends.
   * A longer hold already in place is kept. Does nothing outside a reaction.
   * @param {number} delayMs
   */
  static runNotBefore(delayMs) {
    if (delayMs == null) {
      throw new ReactiveException("runNotBefore requires a delay");
    }
    Reaction.current?.suspend(delayMs);
  }

  /**
   * @param {import("./reactor.js").Reactor} reactor
   * @param {string | undefined} name
   * @param {() => void} lambda
   */
  constructor(reactor, name, lambda) {
    if (reactor == null) {
      throw new ReactiveException("A reaction requires a reactor.");
    }
    /** @type {string | undefined} */
    this.name = name;
    this.isReaction = true;
    this._reactor = reactor;
    this._scheduler = reactor.scheduler;
    this._lambda = lambda ?? (() => {});
    this._disposed = false;
    /** @type {Map<object, number>} */
    this._deps = new Map();
    this._timing = Timing.unscheduled();
    this._executionCount = 0;
    this._seenCount = 0;
    this._generation = 0;
    this.due = Infinity;
    this.sequence = 0;
    this.heapIndex = -1;
  }

  /** How many outermost runs have started. Nested re-entry does not add to this. */
  get executionCount() {
    return this._executionCount;
  }

  /** True once {@link Reaction#dispose} has been called. */
  get disposed() {
    return this._disposed;
  }

  /**
   * Runs this reaction now, on the caller's stack, and returns when that run ends.
   * Allowed when this scheduler's turn is running, or when no scheduler turn is running.
   * Refused while a reaction is recording. After shutdown has begun, does nothing.
   * A disposed reaction runs no user code.
   */
  execute() {
    this._scheduler.execute(this);
  }

  /**
   * Queues a run. `delayMs` is how long the run waits; the default is no wait.
   * Several triggers become one run, at the earliest of their times.
   * A trigger of a reaction that is already queued keeps its place in line.
   * Does nothing on a disposed reaction, and never runs the reaction inline.
   * @param {number} [delayMs]
   */
  trigger(delayMs = 0) {
    const delay = normalizeDelay(delayMs);
    this._scheduler.requeue(this, TimingChange.startIn(this._scheduler.now(), delay));
  }

  /**
   * Holds this reaction for `delayMs`. While the hold lasts, a queued run waits.
   * Does not queue a run. A new hold ends at the later of its own end and the current one.
   * Does nothing on a disposed reaction.
   * @param {number} delayMs
   */
  suspend(delayMs) {
    const delay = normalizeDelay(delayMs);
    this._scheduler.requeue(this, TimingChange.suspendFor(this._scheduler.now(), delay));
  }

  /**
   * Stops this reaction. Subscriptions are dropped immediately, and a queued run
   * no longer calls the original function. Disposing twice does nothing.
   */
  dispose() {
    if (this._disposed) return;
    this._disposed = true;
    this._lambda = null;
    this._reactor._remove(this);
    this._unsubscribeStale(0);
    this._scheduler.requeue(this, TimingChange.immediate());
  }

  /**
   * @param {object} register
   */
  subscribe(register) {
    if (this._disposed) return;
    const prev = this._deps.get(register);
    if (prev !== undefined) {
      if (prev === this._executionCount) return;
      this._deps.set(register, this._executionCount);
      this._seenCount++;
      return;
    }
    this._deps.set(register, this._executionCount);
    this._seenCount++;
    register._addListener(this);
  }

  /** Entry used by the scheduler for a queued run. */
  run() {
    if (this._scheduler.currentReaction != null) {
      throw new ReactiveException(
        "A second reaction cannot start while another reaction is running on this thread.",
      );
    }
    this.nestedRun(false);
  }

  /**
   * @param {boolean} alreadyRunning
   */
  nestedRun(alreadyRunning) {
    if (!alreadyRunning) {
      this._executionCount++;
      this._seenCount = 0;
      this._generation++;
    }
    const scheduler = this._scheduler;
    scheduler._currentReaction = this;
    scheduler._recording = this;
    try {
      this._invoke();
    } finally {
      scheduler._recording = null;
      this._unsubscribeStale(this._executionCount);
      scheduler._currentReaction = null;
    }
  }

  _invoke() {
    const lambda = this._lambda;
    if (lambda == null) return;
    try {
      const result = lambda();
      if (result && typeof result.then === "function") {
        result.then(null, (error) => Reactive.report(error));
      }
    } catch (error) {
      Reactive.report(error);
    }
  }

  /**
   * Drops dependencies not stamped `keep`. A keep of 0 drops all of them.
   * @param {number} keep
   */
  _unsubscribeStale(keep) {
    if (this._deps.size === 0) return;
    if (keep === this._executionCount && this._seenCount === this._deps.size) return;
    for (const [register, stamp] of [...this._deps]) {
      if (stamp === keep) continue;
      this._deps.delete(register);
      register._removeListener(this);
    }
    this._seenCount = keep === this._executionCount ? this._deps.size : 0;
  }
}
