import { ambient } from "./ambient.js";
import { ReactiveException } from "./errors.js";

/**
 * A signal with no stored value. Reading it subscribes the running reaction.
 * {@link Signal.triggerReactions} queues those reactions again.
 */
export class Signal {
  /** @param {string | undefined} [name] */
  constructor(name) {
    /** @type {string | undefined} */
    this.name = name;
    /** @type {Set<import("./reaction.js").Reaction>} */
    this._listeners = new Set();
  }

  /**
   * Subscribes the reaction that is running and recording on this turn.
   * Outside a reaction, and while recording is paused, this does nothing.
   */
  recordRead() {
    ambient.current?.recording?.subscribe(this);
  }

  /**
   * Queues every reaction that has read this signal. Does not change a value.
   * Nothing runs inline.
   */
  triggerReactions() {
    if (this._listeners.size === 0) return;
    const listeners = [...this._listeners];
    for (const listener of listeners) listener.trigger();
  }

  /**
   * @param {import("./reaction.js").Reaction} reaction
   * @returns {boolean}
   */
  _addListener(reaction) {
    if (reaction == null) return false;
    if (this._listeners.has(reaction)) return false;
    this._listeners.add(reaction);
    return true;
  }

  /**
   * @param {import("./reaction.js").Reaction} reaction
   * @returns {boolean}
   */
  _removeListener(reaction) {
    if (reaction == null) return false;
    return this._listeners.delete(reaction);
  }
}

/**
 * One value and the reactions that have read it.
 * The default equality is {@link Object.is}. Pass `equals` for value equality.
 */
export class Register extends Signal {
  /**
   * @param {any} [initial] Stored as given. Nothing is triggered.
   * @param {{ name?: string, equals?: (a: any, b: any) => boolean }} [options]
   */
  constructor(initial, options) {
    super(options?.name);
    this._value = initial;
    const equals = options?.equals ?? Object.is;
    if (typeof equals !== "function") {
      throw new ReactiveException("equals must be a function");
    }
    /** @type {(a: any, b: any) => boolean} */
    this._equals = equals;
  }

  /**
   * The current value. Reading it inside a recording reaction subscribes that reaction.
   * Assigning it writes. An equal value stores nothing and triggers nothing.
   */
  get value() {
    this.recordRead();
    return this._value;
  }

  /**
   * Stores `newValue` and wakes subscribed reactions when it differs from the current value.
   * Records no read.
   * @param {any} newValue
   */
  set value(newValue) {
    this.setValue(newValue);
  }

  /**
   * Writes `newValue` without recording a read.
   * @param {any} newValue
   * @returns {boolean} True when the value was stored.
   */
  setValue(newValue) {
    return this._write(newValue).changed;
  }

  /**
   * Writes `newValue` without recording a read, and returns the previous value
   * whether or not it changed.
   * @param {any} newValue
   * @returns {{ changed: boolean, oldValue: any }}
   */
  exchange(newValue) {
    return this._write(newValue);
  }

  /**
   * Compare first. Store only when the values differ. Trigger only after the store.
   * If `equals` throws, nothing is stored and nothing is triggered.
   * @param {any} newValue
   * @returns {{ changed: boolean, oldValue: any }}
   */
  _write(newValue) {
    const snapshot = this._value;
    if (this._equals(newValue, snapshot)) {
      return { changed: false, oldValue: snapshot };
    }
    this._value = newValue;
    this.triggerReactions();
    return { changed: true, oldValue: snapshot };
  }
}
