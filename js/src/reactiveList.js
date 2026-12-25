import { Reaction } from "./reaction.js";
import { Register, Signal } from "./register.js";

/** Shared empty storage. Never mutated. */
const EMPTY_ITEMS = Object.freeze(/** @type {readonly any[]} */ ([]));

/** Shared empty diff. Never mutated. */
const NO_CHANGES = Object.freeze(/** @type {readonly ListChange[]} */ ([]));

/**
 * What {@link ListVersion#diff} reports for one index.
 * `added` is past the older length, `removed` is past the newer length,
 * and `updated` is an index both pictures have with different values.
 */
export const ChangeKind = Object.freeze({
  /** @type {"added"} */
  added: "added",
  /** @type {"removed"} */
  removed: "removed",
  /** @type {"updated"} */
  updated: "updated",
});

/**
 * One index change from an older picture to a newer one.
 * `previous` is present only when `kind` is `"updated"`.
 * @typedef {object} ListChange
 * @property {"added" | "removed" | "updated"} kind
 * @property {number} index
 * @property {any} value The new value, or for `"removed"` the value that left.
 * @property {any} [previous] The replaced value. Only for `"updated"`.
 */

/**
 * One value's multiplicity and the reactions watching whether it occurs.
 * @typedef {object} PresenceEntry
 * @property {any} sample First stored instance of this equality class.
 * @property {number} count
 * @property {Signal | null} signal
 */

/**
 * An immutable picture of a {@link ReactiveList}.
 * The picture copies the element references into a frozen array. It does not
 * freeze or clone the elements themselves. Reads record nothing: a picture is
 * not a register.
 */
export class ListVersion {
  /**
   * @param {readonly any[]} items
   * @param {(a: any, b: any) => boolean} equals Called as `equals(candidate, stored)`.
   */
  constructor(items, equals) {
    if (!Array.isArray(items)) {
      throw new TypeError("ListVersion items must be an array");
    }
    if (typeof equals !== "function") {
      throw new TypeError("ListVersion equals must be a function");
    }
    /** @type {readonly any[]} */
    this._items = items.length === 0 ? EMPTY_ITEMS : Object.freeze(items.slice());
    /** @type {(a: any, b: any) => boolean} */
    this._equals = equals;
    Object.freeze(this);
  }

  /** The number of elements. Records nothing. */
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
   * The value at `index`. Alias of {@link ListVersion#at}. Records nothing.
   * @param {number} index
   * @returns {any}
   */
  get(index) {
    return this.at(index);
  }

  /**
   * Whether `item` occurs at least once, using this picture's equality.
   * Records nothing.
   * @param {any} item
   * @returns {boolean}
   */
  contains(item) {
    return this.indexOf(item) >= 0;
  }

  /**
   * The first index whose stored value matches `item`, or -1.
   * Records nothing. Comparison is `equals(item, stored)`.
   * @param {any} item
   * @returns {number}
   */
  indexOf(item) {
    const items = this._items;
    const equals = this._equals;
    for (let i = 0; i < items.length; i++) {
      if (equals(item, items[i])) return i;
    }
    return -1;
  }

  /**
   * Changes from `previous` to this picture, in index order.
   * An `updated` entry is an index both pictures have whose values differ.
   * An `added` entry is past the older length. A `removed` entry is past the
   * newer length, and its `value` is the value that left. A longer picture
   * yields additions; a shorter one yields removals. An insert in the middle
   * is therefore `updated` at the shifted indexes and `added` at the new tail.
   * `null` and `undefined` count as an empty previous picture.
   * Diff changes neither picture and records nothing.
   * @param {ListVersion | null | undefined} [previous]
   * @returns {readonly ListChange[]}
   */
  diff(previous) {
    /** @type {readonly any[]} */
    let older;
    if (previous == null) {
      older = EMPTY_ITEMS;
    } else if (previous instanceof ListVersion) {
      older = previous._items;
    } else {
      throw new TypeError("diff expects a list picture, or null");
    }
    const newer = this._items;
    if (older === newer) return NO_CHANGES;
    /** @type {ListChange[]} */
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

  /** Enumerates the elements in index order. Records nothing. */
  [Symbol.iterator]() {
    return this._items[Symbol.iterator]();
  }
}

/**
 * A reactive variable-length sequence.
 * A reaction can depend on one position through {@link ReactiveList#get}, on
 * whether a value occurs through {@link ReactiveList#contains}, or on the whole
 * list through {@link ReactiveList#value}, {@link ReactiveList#count},
 * {@link ReactiveList#indexOf}, and `for...of`. Writes record no read and never
 * run a reaction inline; the scheduler queues it, as with every other register.
 *
 * A position watch follows the index, not the element that moved. An insert or
 * a removal notifies a watched index at or after the edit only when the value
 * now at that index differs, including when the position becomes present or
 * absent. Earlier indexes are left alone. {@link ReactiveList#set} notifies
 * that index only.
 *
 * Element equality is {@link Object.is}, or the `equals` function from
 * construction. It is called as `equals(candidate, stored)` and should be an
 * equivalence. `NaN` matches `NaN`, and `-0` does not match `0`. An equal
 * {@link ReactiveList#set} stores nothing and notifies nobody; the stored
 * instance stays.
 *
 * There are no weak listeners. A subscription lasts until the reaction stops
 * reading that fact or is disposed.
 * @extends Register
 */
export class ReactiveList extends Register {
  /** The picture class, {@link ListVersion}. */
  static Version = ListVersion;

  /**
   * An empty list, or a list holding `items` in order.
   * Construction notifies nobody. Pass `undefined` or omit `items` for an
   * empty list. `null` throws. Any other value must be iterable, so a string
   * is read as its characters.
   * @param {Iterable<any> | null | undefined} [items]
   * @param {{ name?: string, equals?: (a: any, b: any) => boolean }} [options]
   * `equals` compares elements. The default is {@link Object.is}.
   */
  constructor(items, options) {
    const spec = normalizeConstruction(items, options);
    super(undefined, spec.options);
    /** @type {PresenceEntry[]} */
    this._presences = [];
    /** @type {Map<number, Signal>} */
    this._indexes = new Map();
    /** @type {ListVersion} */
    this._empty = new ListVersion([], this._equals);
    /** @type {ListVersion} */
    this._picture = this._empty;
    /** @type {readonly any[]} */
    this._items = this._empty._items;
    this._value = this._empty;
    if (spec.items !== undefined) {
      const buffer = [];
      for (const item of spec.items) {
        buffer.push(item);
        this._noteAdded(item);
      }
      if (buffer.length > 0) this._commitPicture(buffer);
    }
  }

  /**
   * The current picture. Reading it subscribes to the whole list: every write
   * that changes the picture queues the reaction.
   * @returns {ListVersion}
   */
  get value() {
    this.recordRead();
    return this._picture;
  }

  /**
   * The picture is not assigned. Write elements with {@link ReactiveList#set},
   * {@link ReactiveList#add}, or {@link ReactiveList#insert}.
   * @param {never} _ignored
   */
  set value(_ignored) {
    throw new TypeError(
      "A reactive list picture is read-only. Write elements with set, add, or insert.",
    );
  }

  /**
   * The number of elements. Reading it subscribes to the whole list.
   * @returns {number}
   */
  get count() {
    this.recordRead();
    return this._items.length;
  }

  /**
   * The element at `index`, subscribing the running reaction to that position.
   * The watch follows the index. A negative index throws and records nothing.
   * `-0` is index 0. An index past the end records the read and then throws
   * `RangeError`, so a later write that makes the position present or changes
   * it queues the reaction. Outside a reaction this only returns the element.
   * @param {number} index
   * @returns {any}
   */
  get(index) {
    const at = integerIndex(index);
    // Subscribe first. The throw below must not drop the dependency.
    if (Reaction.isRecording) this._indexWatch(at).recordRead();
    if (at >= this._items.length) {
      throw new RangeError(`index ${index} is outside the list`);
    }
    return this._items[at];
  }

  /**
   * Alias of {@link ReactiveList#get}.
   * @param {number} index
   * @returns {any}
   */
  at(index) {
    return this.get(index);
  }

  /**
   * Whether `item` occurs at least once.
   * Inside a reaction this subscribes to that fact. The reaction runs when the
   * number of matches goes from zero to one or from one to zero, including
   * through {@link ReactiveList#clear}. Another copy, or removing one copy
   * while another remains, does not notify it. Matching uses the list's
   * equality (`Object.is` by default).
   * @param {any} item
   * @returns {boolean}
   */
  contains(item) {
    if (!Reaction.isRecording) {
      const entry = this._findEntry(item);
      return entry != null && entry.count > 0;
    }
    return this._watchPresence(item).count > 0;
  }

  /**
   * The first index whose value matches `item`, or -1.
   * Reading it subscribes to the whole list. Matching uses the list's equality.
   * @param {any} item
   * @returns {number}
   */
  indexOf(item) {
    return this.value.indexOf(item);
  }

  /**
   * Appends `item`. Records no read.
   * @param {any} item
   */
  add(item) {
    this.insert(this._items.length, item);
  }

  /**
   * Inserts `item` at `index` and shifts later positions.
   * `index` may be {@link ReactiveList#count}, which appends. A watched index
   * at or after `index` is notified when the value now there differs. Earlier
   * indexes are not. Records no read.
   * @param {number} index
   * @param {any} item
   */
  insert(index, item) {
    const at = integerIndex(index);
    const older = this._items;
    if (at > older.length) {
      throw new RangeError(`index ${index} is outside the list`);
    }
    const next = older.slice();
    next.splice(at, 0, item);
    const watches = this._changedWatches(at, older, next);
    const added = this._noteAdded(item);
    this._commitPicture(next);
    this.triggerReactions();
    if (added.changed && added.signal != null) added.signal.triggerReactions();
    for (const signal of watches) signal.triggerReactions();
  }

  /**
   * Removes the first element that matches `item` and shifts later positions.
   * Records no read.
   * @param {any} item
   * @returns {boolean} True when an element was removed.
   */
  remove(item) {
    const at = this._picture.indexOf(item);
    if (at < 0) return false;
    this.removeAt(at);
    return true;
  }

  /**
   * Removes the element at `index` and shifts later positions.
   * A watched index at or after `index` is notified when the value now there
   * differs, including the index that becomes absent. Records no read.
   * @param {number} index
   */
  removeAt(index) {
    const at = integerIndex(index);
    const older = this._items;
    if (at >= older.length) {
      throw new RangeError(`index ${index} is outside the list`);
    }
    const stored = older[at];
    const next = older.slice();
    next.splice(at, 1);
    const watches = this._changedWatches(at, older, next);
    const removed = this._noteRemoved(stored);
    this._commitPicture(next);
    this.triggerReactions();
    if (removed.changed && removed.signal != null) removed.signal.triggerReactions();
    for (const signal of watches) signal.triggerReactions();
  }

  /**
   * Replaces the value at `index`.
   * Returns true when the picture changed. An equal value stores nothing,
   * publishes nothing, and notifies nobody, and the stored instance stays.
   * An index outside the list throws and publishes nothing. Records no read.
   * Notifies that index's watch, and presence watches whose match count crosses
   * between zero and one.
   * @param {number} index
   * @param {any} value
   * @returns {boolean}
   */
  set(index, value) {
    const at = integerIndex(index);
    const older = this._items;
    if (at >= older.length) {
      throw new RangeError(`index ${index} is outside the list`);
    }
    const previous = older[at];
    if (this._equals(value, previous)) return false;
    const next = older.slice();
    next[at] = value;
    const removed = this._noteRemoved(previous);
    const added = this._noteAdded(value);
    const watch = this._indexes.get(at) ?? null;
    this._commitPicture(next);
    this.triggerReactions();
    if (watch != null) watch.triggerReactions();
    if (removed.changed && removed.signal != null) removed.signal.triggerReactions();
    if (added.changed && added.signal != null) added.signal.triggerReactions();
    return true;
  }

  /**
   * Removes every element.
   * Notifies whole-list reads, watched positions that held a value, and
   * presence reads of values that were present. On an empty list it notifies
   * nobody. Records no read.
   */
  clear() {
    if (this._items.length === 0) return;
    /** @type {Array<[number, Signal]>} */
    const positions = [];
    for (const [index, signal] of this._indexes) {
      if (index < this._items.length) positions.push([index, signal]);
    }
    positions.sort((left, right) => left[0] - right[0]);
    /** @type {Signal[]} */
    const presences = [];
    for (const entry of this._presences) {
      if (entry.count > 0 && entry.signal != null) presences.push(entry.signal);
      entry.count = 0;
    }
    this._commitPicture([]);
    this.triggerReactions();
    for (const [, signal] of positions) signal.triggerReactions();
    for (const signal of presences) signal.triggerReactions();
  }

  /**
   * Enumerates the current picture in index order.
   * Reading the iterator subscribes to the whole list. The walk itself is a
   * snapshot, so a write during the loop does not change which elements it yields.
   */
  [Symbol.iterator]() {
    return this.value[Symbol.iterator]();
  }

  /**
   * Whole-list replacement is not supported. Use {@link ReactiveList#set}.
   * @returns {never}
   */
  setValue() {
    throw new TypeError("Use set(index, value) to replace a list element.");
  }

  /**
   * Whole-list replacement is not supported. Use {@link ReactiveList#set}.
   * @returns {never}
   */
  exchange() {
    throw new TypeError("Use set(index, value) to replace a list element.");
  }

  /**
   * @param {any[]} items A private buffer. The picture copies it.
   */
  _commitPicture(items) {
    if (items.length === 0) {
      this._picture = this._empty;
      this._items = this._empty._items;
    } else {
      const picture = new ListVersion(items, this._equals);
      this._picture = picture;
      this._items = picture._items;
    }
    this._value = this._picture;
  }

  /**
   * Signals for indexes at or after `from` whose value differs between the two arrays.
   * Both missing is unchanged. Equality is evaluated before the picture is published.
   * @param {number} from
   * @param {readonly any[]} older
   * @param {readonly any[]} newer
   * @returns {Signal[]}
   */
  _changedWatches(from, older, newer) {
    /** @type {Array<[number, Signal]>} */
    const found = [];
    for (const [index, signal] of this._indexes) {
      if (index >= from) found.push([index, signal]);
    }
    found.sort((left, right) => left[0] - right[0]);
    /** @type {Signal[]} */
    const signals = [];
    for (const [index, signal] of found) {
      if (!sameSlot(older, newer, index, this._equals)) signals.push(signal);
    }
    return signals;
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

  /**
   * @param {any} item
   * @returns {PresenceEntry}
   */
  _watchPresence(item) {
    let entry = this._findEntry(item);
    if (entry == null) {
      const signal = new Signal();
      entry = { sample: item, count: 0, signal };
      this._presences.push(entry);
      signal.recordRead();
      return entry;
    }
    if (entry.signal == null) entry.signal = new Signal();
    entry.signal.recordRead();
    return entry;
  }

  /**
   * @param {any} item
   * @returns {PresenceEntry | null}
   */
  _findEntry(item) {
    for (let i = 0; i < this._presences.length; i++) {
      const entry = this._presences[i];
      if (this._equals(item, entry.sample)) return entry;
    }
    return null;
  }

  /**
   * @param {any} item
   * @returns {{ changed: boolean, signal: Signal | null }}
   */
  _noteAdded(item) {
    let entry = this._findEntry(item);
    if (entry == null) {
      entry = { sample: item, count: 0, signal: null };
      this._presences.push(entry);
    }
    const changed = entry.count === 0;
    entry.count += 1;
    return { changed, signal: entry.signal };
  }

  /**
   * @param {any} item
   * @returns {{ changed: boolean, signal: Signal | null }}
   */
  _noteRemoved(item) {
    const entry = this._findEntry(item);
    if (entry == null || entry.count === 0) {
      throw new Error("ReactiveList lost count of a removed value.");
    }
    entry.count -= 1;
    return { changed: entry.count === 0, signal: entry.signal };
  }
}

/**
 * @param {Iterable<any> | null | undefined} items
 * @param {{ name?: string, equals?: (a: any, b: any) => boolean } | null | undefined} options
 */
function normalizeConstruction(items, options) {
  if (options != null && (typeof options !== "object" || Array.isArray(options))) {
    throw new TypeError("ReactiveList options must be an object");
  }
  if (items === null) {
    throw new TypeError("ReactiveList items must not be null");
  }
  if (items !== undefined && typeof items[Symbol.iterator] !== "function") {
    throw new TypeError("ReactiveList items must be iterable");
  }
  return { items, options: options ?? undefined };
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

/**
 * True when both arrays hold an equal value at `index`, or both lack it.
 * @param {readonly any[]} older
 * @param {readonly any[]} newer
 * @param {number} index
 * @param {(a: any, b: any) => boolean} equals
 */
function sameSlot(older, newer, index, equals) {
  const inOld = index < older.length;
  const inNew = index < newer.length;
  if (inOld !== inNew) return false;
  if (!inOld) return true;
  return equals(newer[index], older[index]);
}
