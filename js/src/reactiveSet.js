import { Reaction } from "./reaction.js";
import { ReactiveException } from "./errors.js";
import { ChangeKind } from "./reactiveList.js";
import { Register, Signal } from "./register.js";

/** Shared empty storage. Never mutated. */
const EMPTY_ITEMS = Object.freeze(/** @type {readonly any[]} */ ([]));

/** Shared empty diff. Never mutated. */
const NO_CHANGES = Object.freeze(/** @type {readonly SetChange[]} */ ([]));

/**
 * How a set decides that two values are the same element, and how it orders them.
 * `compare` replaces `equals` when it is present: a result of zero is one element.
 * @typedef {object} MemberMatch
 * @property {(candidate: any, stored: any) => boolean} equals
 * @property {((a: any, b: any) => number) | null} compare
 */

/**
 * One element change from an older set picture to a newer one.
 * `previous` is present only when `kind` is `"updated"`.
 * @typedef {object} SetChange
 * @property {"added" | "removed" | "updated"} kind
 * @property {any} item The added instance, the removed instance, or the instance now stored.
 * @property {any} [previous] The instance that was stored. Only for `"updated"`.
 */

/**
 * One element's presence watch.
 * @typedef {object} PresenceWatch
 * @property {any} sample
 * @property {Signal} signal
 */

/**
 * An immutable picture of a {@link ReactiveSet}.
 * Enumeration follows insertion order, or `compare` order when the set was given one.
 * Reads record nothing. A picture keeps no older picture alive.
 */
export class SetVersion {
  /**
   * @param {readonly any[]} items
   * @param {MemberMatch} match
   * @param {object} owner
   * @param {SetVersion | null} [empty] The shared empty picture of `owner`.
   */
  constructor(items, match, owner, empty) {
    if (!Array.isArray(items)) {
      throw new TypeError("SetVersion items must be an array");
    }
    if (match == null || typeof match.equals !== "function") {
      throw new TypeError("SetVersion match.equals must be a function");
    }
    if (match.compare != null && typeof match.compare !== "function") {
      throw new TypeError("SetVersion match.compare must be a function");
    }
    if (owner == null) {
      throw new TypeError("SetVersion requires an owner");
    }
    /** @type {readonly any[]} */
    this._items = items.length === 0 ? EMPTY_ITEMS : Object.freeze(items.slice());
    /** @type {MemberMatch} */
    this._match = match;
    /** @type {object} */
    this._owner = owner;
    /** @type {SetVersion} */
    this._empty = empty ?? /** @type {SetVersion} */ (/** @type {unknown} */ (this));
    Object.freeze(this);
  }

  /** The number of elements. Records nothing. */
  get count() {
    return this._items.length;
  }

  /**
   * Whether this picture holds `item`. Records nothing.
   * @param {any} item
   * @returns {boolean}
   */
  contains(item) {
    return this._find(item) >= 0;
  }

  /**
   * Net changes from `previous` to this picture.
   * `added` and `removed` carry the element in `item`. `updated` means both
   * pictures hold the element as different instances: `item` is the instance in
   * this picture and `previous` is the one that was stored. A sorted set lists
   * the changes in compare order. An unsorted set lists removals and updates in
   * the older picture's order, then additions in this picture's order.
   * `null` and `undefined` count as empty. A picture of another set throws
   * {@link ReactiveException}. Diff changes neither picture and records nothing.
   * @param {SetVersion | null | undefined} [previous]
   * @returns {readonly SetChange[]}
   */
  diff(previous) {
    if (previous == null) {
      return changesFromAdded(this._items);
    }
    if (!(previous instanceof SetVersion) || previous._owner !== this._owner) {
      throw new ReactiveException("Versions can only be compared if they come from the same set.");
    }
    if (previous === this || previous._items === this._items) return NO_CHANGES;
    const compare = this._match.compare;
    if (compare != null) return diffSorted(previous._items, this._items, compare);
    return diffInsertion(previous._items, this._items, this._match.equals);
  }

  /** Enumerates the elements. Records nothing. */
  [Symbol.iterator]() {
    return this._items[Symbol.iterator]();
  }

  /**
   * A picture with `item` added, or this picture when it is already present.
   * The stored instance stays when the element is present.
   * @param {any} item
   * @returns {SetVersion}
   */
  _added(item) {
    if (this._find(item) >= 0) return this;
    const next = this._items.slice();
    const compare = this._match.compare;
    if (compare != null) {
      const at = lowerBound(next, item, compare, identity);
      next.splice(at, 0, item);
    } else {
      next.push(item);
    }
    return new SetVersion(next, this._match, this._owner, this._empty);
  }

  /**
   * A picture without `item`, or this picture when it is absent.
   * @param {any} item
   * @returns {SetVersion}
   */
  _removed(item) {
    const index = this._find(item);
    if (index < 0) return this;
    if (this._items.length === 1) return this._empty;
    const next = this._items.slice();
    next.splice(index, 1);
    return new SetVersion(next, this._match, this._owner, this._empty);
  }

  /**
   * A picture that stores `item` in place of the equal element, or this picture
   * when that instance is already stored. Returns null when the element is absent.
   * @param {any} item
   * @returns {SetVersion | null}
   */
  _replaced(item) {
    const index = this._find(item);
    if (index < 0) return null;
    if (Object.is(this._items[index], item)) return this;
    const next = this._items.slice();
    next[index] = item;
    return new SetVersion(next, this._match, this._owner, this._empty);
  }

  /**
   * @param {any} item
   * @returns {number}
   */
  _find(item) {
    const compare = this._match.compare;
    if (compare != null) {
      const at = lowerBound(this._items, item, compare, identity);
      if (at < this._items.length && compare(this._items[at], item) === 0) return at;
      return -1;
    }
    const equals = this._match.equals;
    for (let i = 0; i < this._items.length; i++) {
      if (equals(item, this._items[i])) return i;
    }
    return -1;
  }
}

/**
 * A reactive set.
 * A reaction can depend on one element through {@link ReactiveSet#contains}, or
 * on the whole set through {@link ReactiveSet#values}, {@link ReactiveSet#count},
 * and `for...of`. Writes record no read. A write that leaves the contents
 * unchanged stores nothing, publishes nothing, and notifies nobody. The stored
 * instance of an element that is added again stays.
 *
 * Without `compare`, membership uses `equals` (default {@link Object.is}) and
 * enumeration follows insertion order. With `compare`, a result of zero is the
 * same element, `equals` is not consulted for membership, and enumeration and
 * {@link SetVersion#diff} follow compare order. `NaN` matches `NaN` under
 * {@link Object.is}, and `-0` does not match `0`.
 *
 * There are no weak listeners. Creating a set needs no scheduler.
 * @extends Register
 */
export class ReactiveSet extends Register {
  /** The picture class, {@link SetVersion}. */
  static Version = SetVersion;

  /**
   * An empty set, or a set holding the distinct elements of `items`.
   * The first instance of each element is the one that is stored. Construction
   * notifies nobody. `null` throws.
   * @param {Iterable<any> | { name?: string, equals?: (a: any, b: any) => boolean, compare?: (a: any, b: any) => number } | null | undefined} [items]
   * @param {{ name?: string, equals?: (a: any, b: any) => boolean, compare?: (a: any, b: any) => number }} [options]
   * `equals` matches elements when `compare` is omitted. `compare` orders the
   * set and replaces `equals`: zero means the same element.
   */
  constructor(items, options) {
    const spec = normalizeConstruction(items, options);
    super(undefined, spec.registerOptions);
    /** @type {((a: any, b: any) => number) | null} */
    this._compare = spec.compare;
    /** @type {MemberMatch} */
    this._match = Object.freeze({
      equals: this._equals,
      compare: spec.compare,
    });
    /** @type {PresenceWatch[]} */
    this._presences = [];
    /** @type {SetVersion} */
    this._empty = new SetVersion([], this._match, this, null);
    /** @type {SetVersion} */
    this._picture = this._empty;
    if (spec.items !== undefined) {
      if (spec.items === null) throw new TypeError("ReactiveSet items must not be null");
      if (typeof spec.items[Symbol.iterator] !== "function") {
        throw new TypeError("ReactiveSet items must be iterable");
      }
      let picture = this._empty;
      for (const item of spec.items) picture = picture._added(item);
      this._picture = picture;
    }
    this._value = this._picture;
  }

  /**
   * True when `compare` orders this set.
   * This is fixed at construction and records nothing.
   * @returns {boolean}
   */
  get sorted() {
    return this._compare != null;
  }

  /**
   * A set picture is read with {@link ReactiveSet#values}.
   * @returns {never}
   */
  get value() {
    throw new TypeError("A reactive set has no value. Read values.");
  }

  /**
   * A set picture is not assigned.
   * @param {never} _ignored
   */
  set value(_ignored) {
    throw new TypeError("A reactive set has no value. Change it with add, remove, set, or apply.");
  }

  /**
   * The current picture. Reading it subscribes to the whole set.
   * The same picture object is returned until the contents change.
   * @returns {SetVersion}
   */
  get values() {
    this.recordRead();
    return this._picture;
  }

  /**
   * The number of elements. Reading it subscribes to the whole set.
   * @returns {number}
   */
  get count() {
    this.recordRead();
    return this._picture.count;
  }

  /**
   * Whether `item` is in the set.
   * Inside a reaction this subscribes to that element's presence, including
   * when it is absent. Adding or removing it, including through
   * {@link ReactiveSet#clear}, queues the reaction. Other elements do not.
   * @param {any} item
   * @returns {boolean}
   */
  contains(item) {
    if (!Reaction.isRecording) return this._picture.contains(item);
    let entry = this._findEntry(item);
    if (entry == null) {
      entry = { sample: item, signal: new Signal() };
      this._presences.push(entry);
    }
    entry.signal.recordRead();
    return this._picture.contains(item);
  }

  /**
   * Adds `item` when it is absent. Records no read.
   * When the element is present, the stored instance stays and nothing is triggered.
   * @param {any} item
   * @returns {boolean} True when the element was added.
   */
  add(item) {
    const next = this._picture._added(item);
    if (next === this._picture) return false;
    const signal = this._findEntry(item)?.signal ?? null;
    this._commit(next);
    this.triggerReactions();
    if (signal != null) signal.triggerReactions();
    return true;
  }

  /**
   * Removes `item` when it is present. Records no read.
   * @param {any} item
   * @returns {boolean} True when the element was removed.
   */
  remove(item) {
    const next = this._picture._removed(item);
    if (next === this._picture) return false;
    const signal = this._findEntry(item)?.signal ?? null;
    this._commit(next);
    this.triggerReactions();
    if (signal != null) signal.triggerReactions();
    return true;
  }

  /**
   * Removes every element. Records no read.
   * Notifies whole-set reads and the presence reads of the elements that were
   * there. On an empty set it notifies nobody.
   */
  clear() {
    if (this._picture.count === 0) return;
    const previous = this._picture;
    /** @type {Signal[]} */
    const signals = [];
    for (const item of previous) {
      const signal = this._findEntry(item)?.signal;
      if (signal != null) signals.push(signal);
    }
    this._commit(this._empty);
    this.triggerReactions();
    for (const signal of signals) signal.triggerReactions();
  }

  /**
   * Makes the contents equal to `items` in one write.
   * The stored instance of an element already present stays. Whole-set reads
   * run once, and presence reads run only for elements added or removed.
   * Records no read. A null sequence throws.
   * @param {Iterable<any> | null} items
   * @returns {boolean} True when the contents changed.
   */
  set(items) {
    const incoming = readMembers(items, this._match);
    const removed = [];
    const added = [];
    let next = this._picture;
    for (const item of this._picture) {
      if (!hasMember(incoming, item, this._match)) {
        next = next._removed(item);
        removed.push(item);
      }
    }
    for (const item of incoming) {
      if (!this._picture.contains(item)) {
        next = next._added(item);
        added.push(item);
      }
    }
    if (removed.length === 0 && added.length === 0) return false;
    this._commit(next);
    this._notify(removed, added);
    return true;
  }

  /**
   * Executes `changes` as a recipe, in one write.
   * `removed` steps run first, then `added`, then `updated`, each on the
   * contents left by the steps before it. `updated` stores the given `item` in
   * place of the equal element. A `removed` or `updated` of an absent element,
   * or an `added` of a present one, throws {@link ReactiveException} and leaves
   * the set unchanged. Records no read. One picture is published when the
   * contents change. Presence reads run only for elements the net change added
   * or removed.
   * @param {Iterable<SetChange> | null} changes
   * @returns {boolean}
   */
  apply(changes) {
    const recipe = readChanges(changes);
    let next = this._picture;
    for (const change of recipe) {
      if (change.kind !== ChangeKind.removed) continue;
      const removed = next._removed(change.item);
      if (removed === next) {
        throw new ReactiveException("Apply cannot remove an element that is not in the set.");
      }
      next = removed;
    }
    for (const change of recipe) {
      if (change.kind !== ChangeKind.added) continue;
      if (next.contains(change.item)) {
        throw new ReactiveException("Apply cannot add an element that is already in the set.");
      }
      next = next._added(change.item);
    }
    for (const change of recipe) {
      if (change.kind !== ChangeKind.updated) continue;
      const replaced = next._replaced(change.item);
      if (replaced == null) {
        throw new ReactiveException("Apply cannot update an element that is not in the set.");
      }
      next = replaced;
    }
    const net = next.diff(this._picture);
    if (net.length === 0) return false;
    /** @type {any[]} */
    const touched = [];
    for (const change of net) {
      if (change.kind === ChangeKind.updated) continue;
      touched.push(change.item);
    }
    this._commit(next);
    this._notify(touched, []);
    return true;
  }

  /**
   * Enumerates the current picture.
   * Reading the iterator subscribes to the whole set.
   */
  [Symbol.iterator]() {
    return this.values[Symbol.iterator]();
  }

  /**
   * Whole-set replacement through the register is not supported. Use {@link ReactiveSet#set}.
   * @returns {never}
   */
  setValue() {
    throw new TypeError("Use set(items) to replace the contents of a set.");
  }

  /**
   * Whole-set replacement through the register is not supported. Use {@link ReactiveSet#set}.
   * @returns {never}
   */
  exchange() {
    throw new TypeError("Use set(items) to replace the contents of a set.");
  }

  /**
   * @param {SetVersion} picture
   */
  _commit(picture) {
    this._picture = picture.count === 0 ? this._empty : picture;
    this._value = this._picture;
  }

  /**
   * @param {readonly any[]} removed
   * @param {readonly any[]} added
   */
  _notify(removed, added) {
    /** @type {Signal[]} */
    const signals = [];
    for (const item of removed) {
      const signal = this._findEntry(item)?.signal;
      if (signal != null) signals.push(signal);
    }
    for (const item of added) {
      const signal = this._findEntry(item)?.signal;
      if (signal != null) signals.push(signal);
    }
    this.triggerReactions();
    for (const signal of signals) signal.triggerReactions();
  }

  /**
   * @param {any} item
   * @returns {PresenceWatch | null}
   */
  _findEntry(item) {
    for (let i = 0; i < this._presences.length; i++) {
      const entry = this._presences[i];
      if (sameMember(this._match, item, entry.sample)) return entry;
    }
    return null;
  }
}

/**
 * @param {Iterable<any> | { name?: string, equals?: (a: any, b: any) => boolean, compare?: (a: any, b: any) => number } | null | undefined} items
 * @param {{ name?: string, equals?: (a: any, b: any) => boolean, compare?: (a: any, b: any) => number } | null | undefined} options
 */
function normalizeConstruction(items, options) {
  const split = splitItemsAndOptions(items, options, "ReactiveSet");
  const compare = optionalFunction(split.options?.compare, "compare");
  const equals = split.options?.equals;
  /** @type {{ name?: string, equals?: (a: any, b: any) => boolean } | undefined} */
  let registerOptions;
  if (split.options?.name !== undefined || equals !== undefined) {
    registerOptions = {};
    if (split.options?.name !== undefined) registerOptions.name = split.options.name;
    if (equals !== undefined) registerOptions.equals = equals;
  }
  return { items: split.items, compare, registerOptions };
}

/**
 * @param {any} items
 * @param {any} options
 * @param {string} label
 */
function splitItemsAndOptions(items, options, label) {
  if (options !== undefined) {
    return { items, options: plainOptions(options, label) };
  }
  if (items === undefined) return { items: undefined, options: undefined };
  if (isOptionsObject(items)) return { items: undefined, options: /** @type {any} */ (items) };
  return { items, options: undefined };
}

/**
 * @param {any} options
 * @param {string} label
 */
function plainOptions(options, label) {
  if (options == null) return undefined;
  if (typeof options !== "object" || Array.isArray(options)) {
    throw new TypeError(`${label} options must be an object`);
  }
  return options;
}

/**
 * A plain options bag, not an iterable of elements.
 * @param {any} value
 * @returns {boolean}
 */
function isOptionsObject(value) {
  return value != null
    && typeof value === "object"
    && !Array.isArray(value)
    && typeof value[Symbol.iterator] !== "function";
}

/**
 * @param {any} value
 * @param {string} label
 * @returns {((a: any, b: any) => any) | null}
 */
function optionalFunction(value, label) {
  if (value == null) return null;
  if (typeof value !== "function") throw new TypeError(`${label} must be a function`);
  return value;
}

/**
 * @param {Iterable<any> | null} items
 * @param {MemberMatch} match
 * @returns {any[]}
 */
function readMembers(items, match) {
  if (items == null) throw new TypeError("items must not be null");
  if (typeof items[Symbol.iterator] !== "function") {
    throw new TypeError("items must be iterable");
  }
  /** @type {any[]} */
  const incoming = [];
  for (const item of items) {
    if (!hasMember(incoming, item, match)) incoming.push(item);
  }
  return incoming;
}

/**
 * @param {Iterable<SetChange> | null} changes
 * @returns {SetChange[]}
 */
function readChanges(changes) {
  if (changes == null) throw new TypeError("changes must not be null");
  if (typeof changes[Symbol.iterator] !== "function") {
    throw new TypeError("changes must be iterable");
  }
  /** @type {SetChange[]} */
  const recipe = [];
  for (const change of changes) {
    if (change == null || typeof change !== "object") {
      throw new TypeError("a change must be an object");
    }
    if (
      change.kind !== ChangeKind.added
      && change.kind !== ChangeKind.removed
      && change.kind !== ChangeKind.updated
    ) {
      throw new ReactiveException("Apply cannot use an unrecognised change.");
    }
    recipe.push(change);
  }
  return recipe;
}

/**
 * @param {readonly any[]} items
 * @param {any} item
 * @param {MemberMatch} match
 */
function hasMember(items, item, match) {
  for (let i = 0; i < items.length; i++) {
    if (sameMember(match, item, items[i])) return true;
  }
  return false;
}

/**
 * @param {MemberMatch} match
 * @param {any} candidate
 * @param {any} stored
 */
function sameMember(match, candidate, stored) {
  if (match.compare != null) return match.compare(candidate, stored) === 0;
  return match.equals(candidate, stored);
}

/**
 * @param {any} value
 */
function identity(value) {
  return value;
}

/**
 * @param {readonly any[]} items
 * @param {any} item
 * @param {(a: any, b: any) => number} compare
 * @param {(value: any) => any} keyOf
 */
function lowerBound(items, item, compare, keyOf) {
  let lo = 0;
  let hi = items.length;
  while (lo < hi) {
    const mid = (lo + hi) >> 1;
    if (compare(keyOf(items[mid]), item) < 0) lo = mid + 1;
    else hi = mid;
  }
  return lo;
}

/**
 * @param {readonly any[]} items
 * @returns {readonly SetChange[]}
 */
function changesFromAdded(items) {
  if (items.length === 0) return NO_CHANGES;
  return Object.freeze(items.map((item) => Object.freeze({
    kind: ChangeKind.added,
    item,
  })));
}

/**
 * @param {readonly any[]} older
 * @param {readonly any[]} newer
 * @param {(candidate: any, stored: any) => boolean} equals
 * @returns {readonly SetChange[]}
 */
function diffInsertion(older, newer, equals) {
  /** @type {SetChange[]} */
  const changes = [];
  for (let i = 0; i < older.length; i++) {
    const previous = older[i];
    const found = findEqual(newer, previous, equals);
    if (found < 0) {
      changes.push(Object.freeze({ kind: ChangeKind.removed, item: previous }));
    } else if (!Object.is(newer[found], previous)) {
      changes.push(Object.freeze({
        kind: ChangeKind.updated,
        item: newer[found],
        previous,
      }));
    }
  }
  for (let i = 0; i < newer.length; i++) {
    if (findEqual(older, newer[i], equals) < 0) {
      changes.push(Object.freeze({ kind: ChangeKind.added, item: newer[i] }));
    }
  }
  return changes.length === 0 ? NO_CHANGES : Object.freeze(changes);
}

/**
 * @param {readonly any[]} older
 * @param {readonly any[]} newer
 * @param {(a: any, b: any) => number} compare
 * @returns {readonly SetChange[]}
 */
function diffSorted(older, newer, compare) {
  /** @type {SetChange[]} */
  const changes = [];
  let left = 0;
  let right = 0;
  while (left < older.length || right < newer.length) {
    if (right >= newer.length) {
      changes.push(Object.freeze({ kind: ChangeKind.removed, item: older[left] }));
      left++;
      continue;
    }
    if (left >= older.length) {
      changes.push(Object.freeze({ kind: ChangeKind.added, item: newer[right] }));
      right++;
      continue;
    }
    const order = compare(older[left], newer[right]);
    if (order === 0) {
      if (!Object.is(older[left], newer[right])) {
        changes.push(Object.freeze({
          kind: ChangeKind.updated,
          item: newer[right],
          previous: older[left],
        }));
      }
      left++;
      right++;
    } else if (order < 0) {
      changes.push(Object.freeze({ kind: ChangeKind.removed, item: older[left] }));
      left++;
    } else {
      changes.push(Object.freeze({ kind: ChangeKind.added, item: newer[right] }));
      right++;
    }
  }
  return changes.length === 0 ? NO_CHANGES : Object.freeze(changes);
}

/**
 * @param {readonly any[]} items
 * @param {any} item
 * @param {(candidate: any, stored: any) => boolean} equals
 */
function findEqual(items, item, equals) {
  for (let i = 0; i < items.length; i++) {
    if (equals(item, items[i])) return i;
  }
  return -1;
}
