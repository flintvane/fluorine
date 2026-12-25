import { Reaction } from "./reaction.js";
import { ChangeKind } from "./reactiveList.js";
import { Register, Signal } from "./register.js";

/** Shared empty storage. Never mutated. */
const EMPTY_ITEMS = Object.freeze(/** @type {readonly any[]} */ ([]));

/** Shared empty diff. Never mutated. */
const NO_CHANGES = Object.freeze(/** @type {readonly ArrayChange[]} */ ([]));

/**
 * One index change from an older array picture to a newer one.
 * `previous` is present only when `kind` is `"updated"`.
 * @typedef {object} ArrayChange
 * @property {"added" | "removed" | "updated"} kind
 * @property {number} index
 * @property {any} value The new value, or for `"removed"` the value that left.
 * @property {any} [previous] The replaced value. Only for `"updated"`.
 */

/**
 * An immutable picture of a {@link ReactiveArray}.
 * The picture copies the slot references into a frozen array. It does not
 * freeze or clone the elements themselves. Reads record nothing.
 */
export class ArrayVersion {
  /**
   * @param {readonly any[]} items
   * @param {(a: any, b: any) => boolean} equals Called as `equals(candidate, stored)`.
   */
  constructor(items, equals) {
    if (!Array.isArray(items)) {
      throw new TypeError("ArrayVersion items must be an array");
    }
    if (typeof equals !== "function") {
      throw new TypeError("ArrayVersion equals must be a function");
    }
    /** @type {readonly any[]} */
    this._items = items.length === 0 ? EMPTY_ITEMS : Object.freeze(items.slice());
    /** @type {(a: any, b: any) => boolean} */
    this._equals = equals;
    Object.freeze(this);
  }

  /** The number of slots. Records nothing. */
  get count() {
    return this._items.length;
  }

  /**
   * The value at `index`. Records nothing.
   * @param {number} index
   * @returns {any}
   */
  at(index) {
    const at = integerIndex(index);
    if (at >= this._items.length) {
      throw new RangeError(`index ${index} is outside the picture`);
    }
    return this._items[at];
  }

  /**
   * The value at `index`. Alias of {@link ArrayVersion#at}. Records nothing.
   * @param {number} index
   * @returns {any}
   */
  get(index) {
    return this.at(index);
  }

  /**
   * Changes from `previous` to this picture, in index order.
   * An `updated` entry is an index both pictures have whose values differ.
   * An `added` entry is past the older length. A `removed` entry is past the
   * newer length, and its `value` is the value that left. Pictures of one
   * array have the same length, so each of those changes is `updated`.
   * `null` and `undefined` count as an empty previous picture.
   * Diff changes neither picture and records nothing.
   * @param {ArrayVersion | null | undefined} [previous]
   * @returns {readonly ArrayChange[]}
   */
  diff(previous) {
    /** @type {readonly any[]} */
    let older;
    if (previous == null) {
      older = EMPTY_ITEMS;
    } else if (previous instanceof ArrayVersion) {
      older = previous._items;
    } else {
      throw new TypeError("diff expects an array picture, or null");
    }
    const newer = this._items;
    if (older === newer) return NO_CHANGES;
    /** @type {ArrayChange[]} */
    const changes = [];
    const limit = older.length < newer.length ? older.length : newer.length;
    const equals = this._equals;
    for (let index = 0; index < limit; index++) {
      if (!equals(newer[index], older[index])) {
        changes.push(Object.freeze({
          kind: ChangeKind.updated,
          index,
          value: newer[index],
          previous: older[index],
        }));
      }
    }
    for (let index = limit; index < newer.length; index++) {
      changes.push(Object.freeze({
        kind: ChangeKind.added,
        index,
        value: newer[index],
      }));
    }
    for (let index = limit; index < older.length; index++) {
      changes.push(Object.freeze({
        kind: ChangeKind.removed,
        index,
        value: older[index],
      }));
    }
    return changes.length === 0 ? NO_CHANGES : Object.freeze(changes);
  }

  /** Enumerates the slots in index order. Records nothing. */
  [Symbol.iterator]() {
    return this._items[Symbol.iterator]();
  }
}

/**
 * A reactive fixed-length sequence of slots.
 * A reaction can depend on one slot through {@link ReactiveArray#get}, or on
 * the whole array through {@link ReactiveArray#value}, {@link ReactiveArray#count},
 * {@link ReactiveArray#length}, and `for...of`. Writing one slot does not move
 * another. The length never changes, so a read of `count` or `length` still
 * runs again when a slot's value changes.
 *
 * An index outside the array throws and records nothing: that index cannot
 * become valid later. Writes record no read and never run a reaction inline.
 *
 * Slot equality is {@link Object.is}, or the `equals` function from
 * construction. It is called as `equals(candidate, stored)`. `NaN` matches
 * `NaN`, and `-0` does not match `0`. An equal write stores nothing, publishes
 * nothing, and notifies nobody; the stored instance stays.
 *
 * There are no weak listeners, and there is no membership test: a slot is not
 * a set element.
 * @extends Register
 */
export class ReactiveArray extends Register {
  /** The picture class, {@link ArrayVersion}. */
  static Version = ArrayVersion;

  /**
   * An array of `length` slots, each `undefined`, or an array holding `items`.
   * Pass a number for the length. Pass an iterable for the initial slots, in
   * order; the length is the number of values it yields. `null` throws.
   * Construction notifies nobody.
   * @param {number | Iterable<any> | null} lengthOrItems
   * @param {{ name?: string, equals?: (a: any, b: any) => boolean }} [options]
   * `equals` compares slot values. The default is {@link Object.is}.
   */
  constructor(lengthOrItems, options) {
    const spec = normalizeConstruction(lengthOrItems, options);
    super(undefined, spec.options);
    /** @type {number} */
    this._length = spec.length;
    /** @type {Map<number, Signal>} */
    this._indexes = new Map();
    /** @type {ArrayVersion} */
    this._empty = new ArrayVersion([], this._equals);
    if (spec.length === 0) {
      this._picture = this._empty;
      this._items = this._empty._items;
    } else {
      const picture = new ArrayVersion(spec.slots, this._equals);
      this._picture = picture;
      this._items = picture._items;
    }
    this._value = this._picture;
  }

  /**
   * The current picture. Reading it subscribes to the whole array: every write
   * that changes a slot queues the reaction.
   * @returns {ArrayVersion}
   */
  get value() {
    this.recordRead();
    return this._picture;
  }

  /**
   * The picture is not assigned. Write a slot with {@link ReactiveArray#set}.
   * @param {never} _ignored
   */
  set value(_ignored) {
    throw new TypeError("A reactive array picture is read-only. Write a slot with set.");
  }

  /**
   * The number of slots, fixed at construction. The same number as {@link ReactiveArray#length}.
   * Reading it subscribes to the whole array.
   * @returns {number}
   */
  get count() {
    this.recordRead();
    return this._length;
  }

  /**
   * The number of slots, fixed at construction. The same number as {@link ReactiveArray#count}.
   * Reading it subscribes to the whole array.
   * @returns {number}
   */
  get length() {
    this.recordRead();
    return this._length;
  }

  /**
   * The value in slot `index`, subscribing the running reaction to that slot only.
   * A negative index, or an index past the end, throws and records nothing.
   * `-0` is index 0. Outside a reaction this only returns the value.
   * @param {number} index
   * @returns {any}
   */
  get(index) {
    const at = integerIndex(index);
    if (at >= this._length) {
      throw new RangeError(`index ${index} is outside the array`);
    }
    if (Reaction.isRecording) this._indexWatch(at).recordRead();
    return this._items[at];
  }

  /**
   * Alias of {@link ReactiveArray#get}.
   * @param {number} index
   * @returns {any}
   */
  at(index) {
    return this.get(index);
  }

  /**
   * Replaces the value at `index`.
   * Returns true when the picture changed. An equal value stores nothing and
   * notifies nobody, and the stored instance stays. An index outside the array
   * throws and publishes nothing. Records no read. Notifies that slot's watch
   * and whole-array reads.
   * @param {number} index
   * @param {any} value
   * @returns {boolean}
   */
  set(index, value) {
    return this.exchange(index, value).changed;
  }

  /**
   * Alias of {@link ReactiveArray#set}. Two arguments are required.
   * @param {number} index
   * @param {any} value
   * @returns {boolean}
   */
  setValue(index, value) {
    if (arguments.length < 2) {
      throw new TypeError("Use setValue(index, value) to replace an array slot.");
    }
    return this.exchange(index, value).changed;
  }

  /**
   * Writes like {@link ReactiveArray#set} and returns the value that was stored.
   * That previous value is not a subscription. If `equals` throws, nothing is
   * stored and nothing is triggered.
   * @param {number} index
   * @param {any} value
   * @returns {{ changed: boolean, oldValue: any }}
   */
  exchange(index, value) {
    if (arguments.length < 2) {
      throw new TypeError("Use exchange(index, value) to replace an array slot.");
    }
    const at = integerIndex(index);
    if (at >= this._length) {
      throw new RangeError(`index ${index} is outside the array`);
    }
    const previous = this._items[at];
    if (this._equals(value, previous)) {
      return { changed: false, oldValue: previous };
    }
    const next = this._items.slice();
    next[at] = value;
    const watch = this._indexes.get(at) ?? null;
    this._commit(next);
    this.triggerReactions();
    if (watch != null) watch.triggerReactions();
    return { changed: true, oldValue: previous };
  }

  /**
   * Enumerates the current picture in index order.
   * Reading the iterator subscribes to the whole array.
   */
  [Symbol.iterator]() {
    return this.value[Symbol.iterator]();
  }

  /**
   * @param {any[]} items A private buffer. The picture copies it.
   */
  _commit(items) {
    const picture = new ArrayVersion(items, this._equals);
    this._picture = picture;
    this._items = picture._items;
    this._value = picture;
  }

  /**
   * @param {number} index
   * @returns {Signal}
   */
  _indexWatch(index) {
    let signal = this._indexes.get(index);
    if (signal == null) {
      signal = new Signal();
      this._indexes.set(index, signal);
    }
    return signal;
  }
}

/**
 * @param {number | Iterable<any> | null | undefined} lengthOrItems
 * @param {{ name?: string, equals?: (a: any, b: any) => boolean } | null | undefined} options
 */
function normalizeConstruction(lengthOrItems, options) {
  if (options != null && (typeof options !== "object" || Array.isArray(options))) {
    throw new TypeError("ReactiveArray options must be an object");
  }
  if (typeof lengthOrItems === "number") {
    if (!Number.isInteger(lengthOrItems)) {
      throw new RangeError("length must be an integer");
    }
    const length = Object.is(lengthOrItems, -0) ? 0 : lengthOrItems;
    if (length < 0) throw new RangeError("length must be at least 0");
    const slots = /** @type {any[]} */ (new Array(length));
    for (let i = 0; i < length; i++) slots[i] = undefined;
    return { length, slots, options: options ?? undefined };
  }
  if (lengthOrItems == null) {
    throw new TypeError("ReactiveArray requires a length or items");
  }
  if (typeof lengthOrItems[Symbol.iterator] !== "function") {
    throw new TypeError("ReactiveArray items must be iterable");
  }
  const slots = [];
  for (const item of lengthOrItems) slots.push(item);
  return { length: slots.length, slots, options: options ?? undefined };
}

/**
 * A non-negative integer index. `-0` is normalized to `0`.
 * Throws before any read is recorded.
 * @param {unknown} index
 * @returns {number}
 */
function integerIndex(index) {
  if (typeof index !== "number" || !Number.isInteger(index)) {
    throw new RangeError("index must be an integer");
  }
  const normalized = Object.is(index, -0) ? 0 : index;
  if (normalized < 0) {
    throw new RangeError("index must be at least 0");
  }
  return normalized;
}
