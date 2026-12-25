import { Reaction } from "./reaction.js";
import { ReactiveException } from "./errors.js";
import { ChangeKind } from "./reactiveList.js";
import { Register, Signal } from "./register.js";
import {
  add as trieAdd,
  defaultHash,
  diff as trieDiff,
  find as trieFind,
  iterate as trieIterate,
  normalizeHash,
  remove as trieRemove,
} from "./hashTrie.js";

const NO_CHANGES = Object.freeze(/** @type {readonly any[]} */ ([]));
const identity = (x) => x;

/**
 * An immutable picture of a {@link ReactiveHashedSet}.
 * Backed by a persistent 32-way hash trie.
 * Reads record nothing. A picture keeps no older picture alive.
 */
export class HashedSetVersion {
  /**
   * @param {import("./hashTrie.js").Leaf | import("./hashTrie.js").Collision | import("./hashTrie.js").Branch | null} root
   * @param {(candidate: any, stored: any) => boolean} equals
   * @param {(item: any) => number} hash
   * @param {object} owner
   */
  constructor(root, equals, hash, owner) {
    if (typeof equals !== "function") {
      throw new TypeError("HashedSetVersion equals must be a function");
    }
    if (typeof hash !== "function") {
      throw new TypeError("HashedSetVersion hash must be a function");
    }
    if (owner == null) {
      throw new TypeError("HashedSetVersion requires an owner");
    }
    this._root = root;
    this._equals = equals;
    this._hash = hash;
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
    return trieFind(this._root, normalizeHash(this._hash(item)), item, identity, this._equals).found;
  }

  /**
   * Net changes from `previous` to this picture.
   * `null` and `undefined` count as empty. A picture of another set throws
   * {@link ReactiveException}. Diff changes neither picture and records nothing.
   * @param {HashedSetVersion | null | undefined} [previous]
   * @returns {readonly { kind: "added" | "removed" | "updated", item: any, previous?: any }[]}
   */
  diff(previous) {
    if (previous == null) {
      if (this._root === null) return NO_CHANGES;
      const changes = [];
      for (const item of trieIterate(this._root)) {
        changes.push(Object.freeze({ kind: ChangeKind.added, item }));
      }
      return Object.freeze(changes);
    }
    if (!(previous instanceof HashedSetVersion) || previous._owner !== this._owner) {
      throw new ReactiveException("Versions can only be compared if they come from the same set.");
    }
    if (previous === this || previous._root === this._root) return NO_CHANGES;
    const changes = [];
    trieDiff(
      previous._root,
      this._root,
      identity,
      this._equals,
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

  /** Enumerates the elements. Records nothing. */
  [Symbol.iterator]() {
    return trieIterate(this._root);
  }
}

/**
 * A reactive hashed set backed by a persistent 32-way hash trie.
 */
export class ReactiveHashedSet extends Register {
  /** The picture class, {@link HashedSetVersion}. */
  static Version = HashedSetVersion;

  /**
   * @param {Iterable<any> | { name?: string, equals?: (a: any, b: any) => boolean, hash?: (item: any) => number } | null | undefined} [items]
   * @param {{ name?: string, equals?: (a: any, b: any) => boolean, hash?: (item: any) => number }} [options]
   */
  constructor(items, options) {
    const spec = normalizeConstruction(items, options);
    super(undefined, spec.registerOptions);
    this._itemEquals = spec.equals;
    this._hash = spec.hash;
    /** @type {Map<number, { sample: any, signal: Signal }[]>} */
    this._presences = new Map();
    this._empty = new HashedSetVersion(null, this._itemEquals, this._hash, this);
    this._picture = this._empty;

    if (spec.items !== undefined) {
      if (spec.items === null) throw new TypeError("ReactiveHashedSet items must not be null");
      if (typeof spec.items[Symbol.iterator] !== "function") {
        throw new TypeError("ReactiveHashedSet items must be iterable");
      }
      let root = null;
      for (const item of spec.items) {
        const res = trieAdd(root, normalizeHash(this._hash(item)), item, identity, this._itemEquals, null);
        root = res.root;
      }
      if (root !== null) {
        this._picture = new HashedSetVersion(root, this._itemEquals, this._hash, this);
      }
    }
    this._value = this._picture;
  }

  /** Always false for a hashed set. Records nothing. */
  get sorted() {
    return false;
  }

  /** The element equality function. Records nothing. */
  get equals() {
    return this._itemEquals;
  }

  /** The element hash function. Records nothing. */
  get hash() {
    return this._hash;
  }

  /**
   * A hashed set has no single value. Read {@link ReactiveHashedSet#values} for the current picture.
   * @returns {never}
   * @throws {TypeError} Always thrown.
   */
  get value() {
    throw new TypeError("A reactive set has no value. Read values.");
  }

  /**
   * A hashed set has no single value to assign. Use `add`, `remove`, `set`, or `apply`.
   * @param {never} _ignored
   * @throws {TypeError} Always thrown.
   */
  set value(_ignored) {
    throw new TypeError("A reactive set has no value. Change it with add, remove, set, or apply.");
  }

  /** The current picture. Subscribes to the whole set. */
  get values() {
    this.recordRead();
    return this._picture;
  }

  /** The number of elements. Subscribes to the whole set. */
  get count() {
    this.recordRead();
    return this._picture.count;
  }

  /**
   * Whether the set contains `item`. Subscribes to that element's membership only:
   * the reaction runs again when `item` is added or removed, not when other elements change.
   * @param {any} item
   * @returns {boolean}
   */
  contains(item) {
    if (!Reaction.isRecording) return this._picture.contains(item);
    this._watch(item).recordRead();
    return this._picture.contains(item);
  }

  /**
   * Adds `item` when no equal element is present. Records no read.
   * @param {any} item
   * @returns {boolean} True when the element was added.
   */
  add(item) {
    const h = normalizeHash(this._hash(item));
    const res = trieAdd(this._picture._root, h, item, identity, this._itemEquals, null);
    if (!res.changed) return false;
    const signal = this._findEntry(item, h)?.signal ?? null;
    this._commitRoot(res.root);
    this.triggerReactions();
    if (signal !== null) signal.triggerReactions();
    return true;
  }

  /**
   * Removes `item` when present. Records no read.
   * @param {any} item
   * @returns {boolean} True when an element was removed.
   */
  remove(item) {
    const h = normalizeHash(this._hash(item));
    const res = trieRemove(this._picture._root, h, item, identity, this._itemEquals);
    if (!res.removed) return false;
    const signal = this._findEntry(item, h)?.signal ?? null;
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
    const signals = [];
    for (const item of trieIterate(this._picture._root)) {
      const h = normalizeHash(this._hash(item));
      const signal = this._findEntry(item, h)?.signal ?? null;
      if (signal !== null) signals.push(signal);
    }
    this._commitRoot(null);
    this.triggerReactions();
    for (const signal of signals) signal.triggerReactions();
  }

  /**
   * Replaces the contents with the distinct elements of `items`, keeping
   * stored instances for surviving elements.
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
      const h = normalizeHash(this._hash(item));
      const existing = trieFind(oldRoot, h, item, identity, this._itemEquals);
      const chosen = existing.found ? existing.entry : item;
      const res = trieAdd(nextRoot, h, chosen, identity, this._itemEquals, null);
      nextRoot = res.root;
    }
    const removed = [];
    const added = [];
    trieDiff(
      oldRoot,
      nextRoot,
      identity,
      this._itemEquals,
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
      const h = normalizeHash(this._hash(ch.item));
      if (ch.kind === ChangeKind.removed) {
        const res = trieRemove(root, h, ch.item, identity, this._itemEquals);
        if (!res.removed) {
          throw new ReactiveException("Apply cannot remove an element that is not in the set.");
        }
        root = res.root;
      } else if (ch.kind === ChangeKind.added) {
        const res = trieAdd(root, h, ch.item, identity, this._itemEquals, null);
        if (!res.changed) {
          throw new ReactiveException("Apply cannot add an element that is already in the set.");
        }
        root = res.root;
      } else {
        const existing = trieFind(root, h, ch.item, identity, this._itemEquals);
        if (!existing.found) {
          throw new ReactiveException("Apply cannot update an element that is not in the set.");
        }
        const res = trieAdd(root, h, ch.item, identity, this._itemEquals, (oldItem, incoming) => ({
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
    trieDiff(
      oldRoot,
      root,
      identity,
      this._itemEquals,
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
   * Whole-set assignment through `setValue` is not supported. Use {@link ReactiveHashedSet#set}.
   * @returns {never}
   * @throws {TypeError} Always thrown.
   */
  setValue() {
    throw new TypeError("Use set(items) to replace the contents of a set.");
  }

  /**
   * Whole-set replacement through `exchange` is not supported. Use {@link ReactiveHashedSet#set}.
   * @returns {never}
   * @throws {TypeError} Always thrown.
   */
  exchange() {
    throw new TypeError("Use set(items) to replace the contents of a set.");
  }

  /** Enumerates the elements of the set. Subscribes to the whole set. */
  [Symbol.iterator]() {
    return this.values[Symbol.iterator]();
  }

  _commitRoot(root) {
    this._picture = root === null ? this._empty : new HashedSetVersion(root, this._itemEquals, this._hash, this);
    this._value = this._picture;
  }

  _notify(removed, added) {
    const signals = [];
    for (const item of removed) {
      const h = normalizeHash(this._hash(item));
      const signal = this._findEntry(item, h)?.signal ?? null;
      if (signal !== null) signals.push(signal);
    }
    for (const item of added) {
      const h = normalizeHash(this._hash(item));
      const signal = this._findEntry(item, h)?.signal ?? null;
      if (signal !== null) signals.push(signal);
    }
    this.triggerReactions();
    for (const signal of signals) signal.triggerReactions();
  }

  _watch(item) {
    const h = normalizeHash(this._hash(item));
    let bucket = this._presences.get(h);
    if (bucket !== undefined) {
      for (let i = 0; i < bucket.length; i++) {
        if (this._itemEquals(item, bucket[i].sample)) return bucket[i].signal;
      }
    } else {
      bucket = [];
      this._presences.set(h, bucket);
    }
    const entry = { sample: item, signal: new Signal() };
    bucket.push(entry);
    return entry.signal;
  }

  _findEntry(item, h) {
    const bucket = this._presences.get(h);
    if (bucket === undefined) return null;
    for (let i = 0; i < bucket.length; i++) {
      if (this._itemEquals(item, bucket[i].sample)) return bucket[i];
    }
    return null;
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
      throw new TypeError("ReactiveHashedSet options must be an object");
    }
  }
  const hasCustomEquals = bag?.equals !== undefined && bag?.equals !== null;
  const hasCustomHash = bag?.hash !== undefined && bag?.hash !== null;
  if (hasCustomEquals && typeof bag.equals !== "function") {
    throw new TypeError("equals must be a function");
  }
  if (hasCustomHash && typeof bag.hash !== "function") {
    throw new TypeError("hash must be a function");
  }
  const equals = hasCustomEquals ? bag.equals : Object.is;
  const hash = hasCustomHash ? bag.hash : (hasCustomEquals ? () => 0 : defaultHash);
  const registerOptions = bag?.name !== undefined ? { name: bag.name } : undefined;
  return { items: source, equals, hash, registerOptions };
}

function isOptionsObject(value) {
  if (value === null || typeof value !== "object") return false;
  if (typeof value[Symbol.iterator] === "function") return false;
  return true;
}
