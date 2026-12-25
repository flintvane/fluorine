import { ReactiveException } from "./errors.js";
import { Reaction } from "./reaction.js";
import { Register } from "./register.js";
import { Scheduler } from "./scheduler.js";

/**
 * Owns a group of reactions and ties them to one scheduler.
 * Dispose it to stop them. Dropping the reactor does not stop them:
 * this port does not use weak references.
 */
export class Reactor {
  /**
   * @param {Scheduler | null | undefined} [scheduler]
   * When omitted, uses {@link Scheduler.current}, then {@link Scheduler.default}.
   * When passed as null, uses {@link Scheduler.default} only.
   */
  constructor(scheduler) {
    const resolved = arguments.length === 0
      ? (Scheduler.current ?? Scheduler.default)
      : (scheduler ?? Scheduler.default);
    if (resolved == null) {
      throw new ReactiveException("A reactor requires a scheduler.");
    }
    if (!(resolved instanceof Scheduler)) {
      throw new ReactiveException("A reactor requires a scheduler.");
    }
    this._scheduler = resolved;
    /** @type {string | undefined} */
    this.name = undefined;
    /** @type {Set<Reaction>} */
    this._reactions = new Set();
    this._disposed = !resolved.tryAddReactor(this);
  }

  /** @returns {Scheduler} */
  get scheduler() {
    return this._scheduler;
  }

  /** @returns {boolean} */
  get disposed() {
    return this._disposed;
  }

  /**
   * Queues `action` on this reactor's scheduler. On a disposed reactor, does nothing.
   * @param {number | (() => void) | null | undefined} delay
   * @param {(() => void) | null | undefined} [action]
   */
  queue(delay, action) {
    if (this._disposed) return;
    this._scheduler.queue(delay, action);
  }

  /**
   * Creates a reaction and queues its first run. The run is never inline.
   * A null function is an empty one. On a disposed reactor, or once the scheduler
   * is shutting down, returns null and creates nothing.
   * @param {string | (() => void) | null | undefined} name
   * @param {(() => void) | null | undefined} [lambda]
   * @returns {Reaction | null}
   */
  add(name, lambda) {
    if (typeof name === "function") {
      lambda = name;
      name = undefined;
    } else if (arguments.length === 1) {
      if (name == null) {
        lambda = null;
        name = undefined;
      } else {
        throw new TypeError("add requires a function");
      }
    }
    if (typeof name !== "string" && name != null) {
      throw new TypeError("add name must be a string");
    }
    if (this._disposed || this._scheduler.isFinishing) return null;
    const reaction = new Reaction(this, name, typeof lambda === "function" ? lambda : () => {});
    if (this._disposed || this._scheduler.isFinishing) return null;
    this._reactions.add(reaction);
    reaction.trigger();
    return reaction;
  }

  /**
   * Keeps `register` equal to what `fn` returns. Readers of the register run only
   * when the result changes. The first run is queued. A null function writes `undefined`.
   * When `disposeOld` is true, a replaced value that has a `dispose` method is disposed
   * after the new value is stored.
   * @template T
   * @param {Register<T>} register
   * @param {(() => T) | null | undefined} fn
   * @param {boolean} [disposeOld]
   * @returns {Reaction | null}
   */
  computed(register, fn, disposeOld = false) {
    if (!(register instanceof Register)) {
      throw new ReactiveException("computed requires a register");
    }
    return this.add(() => {
      const result = typeof fn === "function" ? fn() : undefined;
      if (!disposeOld) {
        register.setValue(result);
        return;
      }
      const { changed, oldValue } = register.exchange(result);
      if (changed && oldValue != null && typeof oldValue.dispose === "function") {
        oldValue.dispose();
      }
    });
  }

  /**
   * Waits until `func` returns a truthy value, then runs `action` once and discards the waiting reaction.
   * The first check is queued on this reactor's scheduler, like {@link Reactor#add}, and never runs inline.
   * While `func` returns a falsy value, the registers it read stay dependencies, so a later change checks again.
   * Once `func` is truthy, the waiting reaction is disposed before `action` runs, so later changes do not
   * run `func` or `action` again. `action` runs with recording paused, so its reads do not subscribe.
   * A null or undefined `action` runs nothing. On a disposed reactor, or once the scheduler is shutting
   * down, nothing is created. The waiting reaction belongs to this reactor: `dispose` or `clear` on the
   * reactor cancels a wait that has not fired yet. An exception from `func` is reported like any reaction
   * exception, and the wait continues. An exception from `action` is reported the same way; the waiting
   * reaction is already discarded by then. Returns `undefined`.
   * @param {() => unknown} func The condition. A truthy result fires the action.
   * @param {(() => void) | null | undefined} action The code to run once, when the condition holds.
   */
  when(func, action) {
    /** @type {Reaction | null} */
    let r = null;
    r = this.add(() => {
      if (!func()) return;
      r?.dispose();
      if (action != null) Reaction.pause(action);
    });
  }

  /**
   * Disposes every reaction. The reactor stays usable.
   */
  clear() {
    for (const reaction of [...this._reactions]) reaction.dispose();
  }

  /**
   * Disposes every reaction and detaches this reactor from its scheduler.
   * Disposing twice does nothing.
   */
  dispose() {
    this._disposeCore(false);
  }

  /** @internal */
  disposeFromShutdown() {
    this._disposeCore(true);
  }

  /**
   * @param {boolean} fromShutdown
   */
  _disposeCore(fromShutdown) {
    if (this._disposed && !fromShutdown) return;
    this._disposed = true;
    const snapshot = [...this._reactions];
    this._reactions.clear();
    for (const reaction of snapshot) {
      if (fromShutdown) reaction._unsubscribeStale(0);
      reaction.dispose();
    }
    this._scheduler.removeReactor(this);
  }

  /** @param {Reaction} reaction */
  _remove(reaction) {
    this._reactions.delete(reaction);
  }
}
