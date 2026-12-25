import { Reaction } from "./reaction.js";
import { ReactiveException } from "./errors.js";
import { ChangeKind } from "./reactiveList.js";
import { Register, Signal } from "./register.js";
import {
  add as treeAdd,
  defaultCompare,
  diff as treeDiff,
  find as treeFind,
  iterate as treeIterate,
  remove as treeRemove,
} from "./blockTree.js";

const NO_CHANGES = Object.freeze(/** @type {readonly any[]} */ ([]));

/**
 * An immutable picture of a {@link ReactiveSortedSet}.
 * Backed by a persistent B+ tree ordered by `compare`.
 * Reads record nothing. A picture keeps no older picture alive.
 */
export class SortedSetVersion {
  /**
   * @param {import("./blockTree.js").Leaf | import("./blockTree.js").Branch | null} root
   * @param {(a: any, b: any) => number} compare
   * @param {object} owner
   */
  constructor(root, compare, owner) {
    if (typeof compare !== "function") {
      throw new TypeError("SortedSetVersion compare must be a function");
    }
    if (owner == null) {
      throw new TypeError("SortedSetVersion requires an owner");
    }
    this._root = root;
    this._compare = compare;
    this._owner = owner;
    Object.freeze(this);
  }

  /** The number of elements. Records nothing. */
  get count() {
    return this._root === null ? 0 : this._root.count;
  }

  /**
   * Whether this picture holds `item`. Records nothing.
   * @param {any} item
   * @returns {boolean}
   */
  contains(item) {
    return treeFind(this._root, item, this._compare).found;
  }

  /**
   * Net changes from `previous` to this picture in comparer order.
   * `null` and `undefined` count as empty. A picture of another set throws
   * {@link ReactiveException}. Diff changes neither picture and records nothing.
   * @param {SortedSetVersion | null | undefined} [previous]
   * @returns {readonly { kind: "added" | "removed" | "updated", item: any, previous?: any }[]}
   */
  diff(previous) {
    if (previous == null) {
      if (this._root === null) return NO_CHANGES;
      const changes = [];
      for (const item of treeIterate(this._root)) {
        changes.push(Object.freeze({ kind: ChangeKind.added, item }));
      }
      return Object.freeze(changes);
    }
    if (!(previous instanceof SortedSetVersion) || previous._owner !== this._owner) {
      throw new ReactiveException("Versions can only be compared if they come from the same set.");
    }
    if (previous === this || previous._root === this._root) return NO_CHANGES;
    const changes = [];
    treeDiff(
      previous._root,
      this._root,
      this._compare,
      (item) => changes.push(Object.freeze({ kind: ChangeKind.added, item })),
      (item) => changes.push(Object.freeze({ kind: ChangeKind.removed, item })),
      (older, newer) => {
        if (!Object.is(older, newer)) {
          changes.push(Object.freeze({ kind: ChangeKind.updated, item: newer, previous: older }));
        }
      },
    );
    return changes.length === 0 ? NO_CHANGES : Object.freeze(changes);
  }

  /** Enumerates the elements in comparer order. Records nothing. */
  [Symbol.iterator]() {
    return treeIterate(this._root);
  }
}

/**
 * A reactive sorted set backed by a persistent B+ tree.
 * Always ordered by `compare` (defaulting to natural order with `null` first).
 */
export class ReactiveSortedSet extends Register {
  /** The picture class, {@link SortedSetVersion}. */
  static Version = SortedSetVersion;

  /**
   * @param {Iterable<any> | { name?: string, compare?: (a: any, b: any) => number } | null | undefined} [items]
   * @param {{ name?: string, compare?: (a: any, b: any) => number }} [options]
   */
  constructor(items, options) {
    const spec = normalizeConstruction(items, options);
    super(undefined, spec.registerOptions);
    /** @type {(a: any, b: any) => number} */
    this._compare = spec.compare;
    /** @type {{ sample: any, signal: Signal }[]} */
    this._presences = [];
    /** @type {SortedSetVersion} */
    this._empty = new SortedSetVersion(null, this._compare, this);
    /** @type {SortedSetVersion} */
    this._picture = this._empty;

    if (spec.items !== undefined) {
      if (spec.items === null) throw new TypeError("ReactiveSortedSet items must not be null");
      if (typeof spec.items[Symbol.iterator] !== "function") {
        throw new TypeError("ReactiveSortedSet items must be iterable");
      }
      let root = null;
      for (const item of spec.items) {
        const res = treeAdd(root, item, this._compare, null);
        root = res.root;
      }
      if (root !== null) {
        this._picture = new SortedSetVersion(root, this._compare, this);
      }
    }
    this._value = this._picture;
  }

  /** Always true for a sorted set. Records nothing. */
  get sorted() {
    return true;
  }

  /** The comparer ordering this set. Records nothing. */
  get compare() {
    return this._compare;
  }

  /**
   * A sorted set has no single value. Read {@link ReactiveSortedSet#values} for the current picture.
   * @returns {never}
   * @throws {TypeError} Always thrown.
   */
  get value() {
    throw new TypeError("A reactive set has no value. Read values.");
  }

  /**
   * A sorted set has no single value to assign. Use `add`, `remove`, `set`, or `apply`.
   * @param {never} _ignored
   * @throws {TypeError} Always thrown.
   */
  set value(_ignored) {
    throw new TypeError("A reactive set has no value. Change it with add, remove, set, or apply.");
  }

  /** The current picture. Reading it subscribes to the whole set. */
  get values() {
    this.recordRead();
    return this._picture;
  }

  /** The number of elements. Reading it subscribes to the whole set. */
  get count() {
    this.recordRead();
    return this._picture.count;
  }

  /**
   * Whether `item` is in the set. Subscribes only to that element's presence.
   * @param {any} item
   * @returns {boolean}
   */
  contains(item) {
    if (!Reaction.isRecording) return this._picture.contains(item);
    this._watch(item).recordRead();
    return this._picture.contains(item);
  }

  /**
   * Adds `item` when absent. Keeps the stored instance when already present.
   * @param {any} item
   * @returns {boolean}
   */
  add(item) {
    const res = treeAdd(this._picture._root, item, this._compare, null);
    if (!res.changed) return false;
    const signal = this._findEntry(item)?.signal ?? null;
    this._commitRoot(res.root);
    this.triggerReactions();
    if (signal !== null) signal.triggerReactions();
    return true;
  }

  /**
   * Removes `item` when present.
   * @param {any} item
   * @returns {boolean}
   */
  remove(item) {
    const res = treeRemove(this._picture._root, item, this._compare);
    if (!res.removed) return false;
    const signal = this._findEntry(item)?.signal ?? null;
    this._commitRoot(res.root);
    this.triggerReactions();
    if (signal !== null) signal.triggerReactions();
    return true;
  }

  /**
   * Removes every element. Records no read. Wakes whole-set readers and any
   * per-element `contains` watchers for removed elements. Does nothing when already empty.
   */
  clear() {
    if (this._picture._root === null) return;
    const oldRoot = this._picture._root;
    const signals = [];
    for (const item of treeIterate(oldRoot)) {
      const signal = this._findEntry(item)?.signal ?? null;
      if (signal !== null) signals.push(signal);
    }
    this._commitRoot(null);
    this.triggerReactions();
    for (const signal of signals) signal.triggerReactions();
  }

  /**
   * Replaces the contents with the distinct elements of `items`, keeping
   * stored instances for elements that remain present.
   * @param {Iterable<any>} items
   * @returns {boolean}
   */
  set(items) {
    if (items == null) throw new TypeError("items must not be null");
    if (typeof items[Symbol.iterator] !== "function") {
      throw new TypeError("items must be iterable");
    }
    const oldRoot = this._picture._root;
    let nextRoot = null;
    for (const item of items) {
      const existing = treeFind(oldRoot, item, this._compare);
      const chosen = existing.found ? existing.item : item;
      const res = treeAdd(nextRoot, chosen, this._compare, null);
      nextRoot = res.root;
    }
    const removed = [];
    const added = [];
    treeDiff(
      oldRoot,
      nextRoot,
      this._compare,
      (item) => added.push(item),
      (item) => removed.push(item),
      () => {},
    );
    if (removed.length === 0 && added.length === 0) return false;
    this._commitRoot(nextRoot);
    this._notify(removed, added);
    return true;
  }

  /**
   * Applies a sequence of changes atomically.
   * @param {Iterable<{ kind: "added" | "removed" | "updated", item: any }>} changes
   * @returns {boolean}
   */
  apply(changes) {
    if (changes == null) throw new TypeError("changes must not be null");
    if (typeof changes[Symbol.iterator] !== "function") {
      throw new TypeError("changes must be iterable");
    }
    const list = [];
    for (const ch of changes) {
      if (ch == null || typeof ch !== "object") {
        throw new TypeError("a change must be an object");
      }
      if (
        ch.kind !== ChangeKind.added &&
        ch.kind !== ChangeKind.removed &&
        ch.kind !== ChangeKind.updated
      ) {
        throw new ReactiveException("Apply cannot use an unrecognised change.");
      }
      list.push(ch);
    }
    if (list.length === 0) return false;

    const oldRoot = this._picture._root;
    let root = oldRoot;
    let instanceChanged = false;
    for (const ch of list) {
      if (ch.kind === ChangeKind.removed) {
        const res = treeRemove(root, ch.item, this._compare);
        if (!res.removed) {
          throw new ReactiveException("Apply cannot remove an element that is not in the set.");
        }
        root = res.root;
      } else if (ch.kind === ChangeKind.added) {
        const res = treeAdd(root, ch.item, this._compare, null);
        if (!res.changed) {
          throw new ReactiveException("Apply cannot add an element that is already in the set.");
        }
        root = res.root;
      } else {
        const existing = treeFind(root, ch.item, this._compare);
        if (!existing.found) {
          throw new ReactiveException("Apply cannot update an element that is not in the set.");
        }
        const res = treeAdd(root, ch.item, this._compare, (oldItem, incoming) => ({
          replace: !Object.is(oldItem, incoming),
          stored: incoming,
        }));
        if (res.changed) instanceChanged = true;
        root = res.root;
      }
    }

    const removed = [];
    const added = [];
    let updated = false;
    treeDiff(
      oldRoot,
      root,
      this._compare,
      (item) => added.push(item),
      (item) => removed.push(item),
      (older, newer) => {
        if (!Object.is(older, newer)) updated = true;
      },
    );
    if (removed.length === 0 && added.length === 0 && !updated && !instanceChanged) {
      return false;
    }
    this._commitRoot(root);
    this._notify(removed, added);
    return true;
  }

  /**
   * Whole-set assignment through `setValue` is not supported. Use {@link ReactiveSortedSet#set}.
   * @returns {never}
   * @throws {TypeError} Always thrown.
   */
  setValue() {
    throw new TypeError("Use set(items) to replace the contents of a set.");
  }

  /**
   * Whole-set replacement through `exchange` is not supported. Use {@link ReactiveSortedSet#set}.
   * @returns {never}
   * @throws {TypeError} Always thrown.
   */
  exchange() {
    throw new TypeError("Use set(items) to replace the contents of a set.");
  }

  /** Enumerates elements in comparer order. Subscribes to the whole set. */
  [Symbol.iterator]() {
    return this.values[Symbol.iterator]();
  }

  /** @param {import("./blockTree.js").Leaf | import("./blockTree.js").Branch | null} root */
  _commitRoot(root) {
    this._picture = root === null ? this._empty : new SortedSetVersion(root, this._compare, this);
    this._value = this._picture;
  }

  /**
   * @param {readonly any[]} removed
   * @param {readonly any[]} added
   */
  _notify(removed, added) {
    const signals = [];
    for (const item of removed) {
      const signal = this._findEntry(item)?.signal ?? null;
      if (signal !== null) signals.push(signal);
    }
    for (const item of added) {
      const signal = this._findEntry(item)?.signal ?? null;
      if (signal !== null) signals.push(signal);
    }
    this.triggerReactions();
    for (const signal of signals) signal.triggerReactions();
  }

  /**
   * @param {any} item
   * @returns {Signal}
   */
  _watch(item) {
    const pos = this._locateEntry(item);
    if (pos.found) return this._presences[pos.index].signal;
    const entry = { sample: item, signal: new Signal() };
    this._presences.splice(pos.index, 0, entry);
    return entry.signal;
  }

  /** @param {any} item */
  _findEntry(item) {
    const pos = this._locateEntry(item);
    return pos.found ? this._presences[pos.index] : null;
  }

  /** @param {any} item */
  _locateEntry(item) {
    let lo = 0;
    let hi = this._presences.length;
    while (lo < hi) {
      const mid = (lo + hi) >>> 1;
      const c = this._compare(item, this._presences[mid].sample);
      if (c === 0) return { found: true, index: mid };
      if (c < 0) hi = mid;
      else lo = mid + 1;
    }
    return { found: false, index: lo };
  }
}

function normalizeConstruction(items, options) {
  let source = items;
  let bag = options;
  if (options === undefined && isOptionsObject(items)) {
    source = undefined;
    bag = items;
  }
  if (bag !== undefined) {
    if (bag === null || typeof bag !== "object" || Array.isArray(bag)) {
      throw new TypeError("ReactiveSortedSet options must be an object");
    }
  }
  let compare = defaultCompare;
  if (bag?.compare !== undefined && bag?.compare !== null) {
    if (typeof bag.compare !== "function") {
      throw new TypeError("compare must be a function");
    }
    compare = bag.compare;
  }
  const registerOptions = bag?.name !== undefined ? { name: bag.name } : undefined;
  return { items: source, compare, registerOptions };
}

function isOptionsObject(value) {
  if (value === null || typeof value !== "object") return false;
  if (typeof value[Symbol.iterator] === "function") return false;
  return true;
}
