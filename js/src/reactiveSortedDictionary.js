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
 * An immutable picture of a {@link ReactiveSortedDictionary}.
 * Backed by a persistent B+ tree ordered by key `compare`.
 * Reads record nothing.
 */
export class SortedDictionaryVersion {
  /**
   * @param {import("./blockTree.js").Leaf | import("./blockTree.js").Branch | null} root
   * @param {(a: any, b: any) => number} compare
   * @param {(candidate: any, stored: any) => boolean} valueEquals
   * @param {object} owner
   */
  constructor(root, compare, valueEquals, owner) {
    if (typeof compare !== "function") {
      throw new TypeError("SortedDictionaryVersion compare must be a function");
    }
    if (typeof valueEquals !== "function") {
      throw new TypeError("SortedDictionaryVersion value equality must be a function");
    }
    if (owner == null) {
      throw new TypeError("SortedDictionaryVersion requires an owner");
    }
    this._root = root;
    this._compare = compare;
    this._entryCompare = (a, b) => compare(a.key, b.key);
    this._valueEquals = valueEquals;
    this._owner = owner;
    Object.freeze(this);
  }

  /** The number of keys. Records nothing. */
  get count() {
    return this._root === null ? 0 : this._root.count;
  }

  /** The keys in comparer order. Records nothing. */
  get keys() {
    const out = [];
    for (const entry of treeIterate(this._root)) out.push(entry.key);
    return Object.freeze(out);
  }

  /** The values in key order. Records nothing. */
  get values() {
    const out = [];
    for (const entry of treeIterate(this._root)) out.push(entry.value);
    return Object.freeze(out);
  }

  /**
   * Whether this picture holds `key`. A null key throws. Records nothing.
   * @param {any} key
   * @returns {boolean}
   */
  containsKey(key) {
    requireKey(key);
    return treeFind(this._root, { key }, this._entryCompare).found;
  }

  /**
   * The value stored for `key`, without recording a read. A null key throws.
   * @param {any} key
   * @returns {{ found: boolean, value: any }}
   */
  tryGetValue(key) {
    requireKey(key);
    const res = treeFind(this._root, { key }, this._entryCompare);
    if (!res.found) return { found: false, value: undefined };
    return { found: true, value: res.item.value };
  }

  /**
   * The value stored for `key`. Throws when absent or when `key` is null.
   * @param {any} key
   * @returns {any}
   */
  get(key) {
    const res = this.tryGetValue(key);
    if (!res.found) {
      throw new Error("The given key was not present in the dictionary.");
    }
    return res.value;
  }

  /**
   * Net changes from `previous` to this picture in comparer order.
   * @param {SortedDictionaryVersion | null | undefined} [previous]
   * @returns {readonly { kind: "added" | "removed" | "updated", key: any, value: any, previousValue?: any }[]}
   */
  diff(previous) {
    if (previous == null) {
      if (this._root === null) return NO_CHANGES;
      const changes = [];
      for (const entry of treeIterate(this._root)) {
        changes.push(Object.freeze({ kind: ChangeKind.added, key: entry.key, value: entry.value }));
      }
      return Object.freeze(changes);
    }
    if (!(previous instanceof SortedDictionaryVersion) || previous._owner !== this._owner) {
      throw new ReactiveException("Versions can only be compared if they come from the same dictionary.");
    }
    if (previous === this || previous._root === this._root) return NO_CHANGES;
    const changes = [];
    treeDiff(
      previous._root,
      this._root,
      this._entryCompare,
      (entry) => changes.push(Object.freeze({ kind: ChangeKind.added, key: entry.key, value: entry.value })),
      (entry) => changes.push(Object.freeze({ kind: ChangeKind.removed, key: entry.key, value: entry.value })),
      (older, newer) => {
        if (!this._valueEquals(newer.value, older.value)) {
          changes.push(Object.freeze({
            kind: ChangeKind.updated,
            key: newer.key,
            value: newer.value,
            previousValue: older.value,
          }));
        }
      },
    );
    return changes.length === 0 ? NO_CHANGES : Object.freeze(changes);
  }

  /** Enumerates `[key, value]` pairs in comparer order. Records nothing. */
  *[Symbol.iterator]() {
    for (const entry of treeIterate(this._root)) {
      yield [entry.key, entry.value];
    }
  }
}

/**
 * A reactive sorted dictionary backed by a persistent B+ tree.
 * Always ordered by key `compare`.
 */
export class ReactiveSortedDictionary extends Register {
  /** The picture class, {@link SortedDictionaryVersion}. */
  static Version = SortedDictionaryVersion;

  /**
   * @param {Iterable<[any, any] | { key: any, value: any }> | { name?: string, compare?: (a: any, b: any) => number, valueEquals?: (a: any, b: any) => boolean } | null | undefined} [entries]
   * @param {{ name?: string, compare?: (a: any, b: any) => number, valueEquals?: (a: any, b: any) => boolean }} [options]
   */
  constructor(entries, options) {
    const spec = normalizeConstruction(entries, options);
    super(undefined, spec.registerOptions);
    this._compare = spec.compare;
    this._entryCompare = (a, b) => this._compare(a.key, b.key);
    this._valueEquals = spec.valueEquals;
    /** @type {{ sample: any, presence: Signal | null, value: Signal | null }[]} */
    this._slots = [];
    this._empty = new SortedDictionaryVersion(null, this._compare, this._valueEquals, this);
    this._picture = this._empty;

    if (spec.entries !== undefined) {
      if (spec.entries === null) throw new TypeError("ReactiveSortedDictionary entries must not be null");
      if (typeof spec.entries[Symbol.iterator] !== "function") {
        throw new TypeError("ReactiveSortedDictionary entries must be iterable");
      }
      let root = null;
      for (const raw of spec.entries) {
        const pair = readEntry(raw);
        requireKey(pair.key);
        const res = treeAdd(root, Object.freeze({ key: pair.key, value: pair.value }), this._entryCompare, null);
        root = res.root;
      }
      if (root !== null) {
        this._picture = new SortedDictionaryVersion(root, this._compare, this._valueEquals, this);
      }
    }
    this._value = this._picture;
  }

  /** Always true for a sorted dictionary. Records nothing. */
  get sorted() {
    return true;
  }

  /** The key comparer. Records nothing. */
  get compare() {
    return this._compare;
  }

  /** The value equality function. Records nothing. */
  get valueEquals() {
    return this._valueEquals;
  }

  /**
   * A sorted dictionary has no single value. Read {@link ReactiveSortedDictionary#entries} for the current picture.
   * @returns {never}
   * @throws {TypeError} Always thrown.
   */
  get value() {
    throw new TypeError("A reactive dictionary has no value. Read entries.");
  }

  /**
   * A sorted dictionary has no single value to assign. Write entries with `set`, `add`, `remove`, or `apply`.
   * @param {never} _ignored
   * @throws {TypeError} Always thrown.
   */
  set value(_ignored) {
    throw new TypeError("A reactive dictionary has no value. Write entries with set, setValue, or add.");
  }

  /** The current picture. Subscribes to the whole dictionary. */
  get entries() {
    this.recordRead();
    return this._picture;
  }

  /** The number of keys. Subscribes to the whole dictionary. */
  get count() {
    this.recordRead();
    return this._picture.count;
  }

  /** The keys in comparer order. Subscribes to the whole dictionary. */
  get keys() {
    return this.entries.keys;
  }

  /** The values in key order. Subscribes to the whole dictionary. */
  get values() {
    return this.entries.values;
  }

  /**
   * Whether `key` is present. Subscribes to that key's presence only:
   * replacing its value does not wake this reaction.
   * @param {any} key
   * @returns {boolean}
   * @throws {TypeError} When `key` is `null`.
   */
  containsKey(key) {
    requireKey(key);
    if (!Reaction.isRecording) return this._picture.containsKey(key);
    this._watch(key, "presence").recordRead();
    return this._picture.containsKey(key);
  }

  /**
   * Looks up `key` and returns `{ found, value }`. Subscribes to that key's value
   * and presence, including when `key` is absent.
   * @param {any} key
   * @returns {{ found: boolean, value: any }}
   * @throws {TypeError} When `key` is `null`.
   */
  tryGetValue(key) {
    requireKey(key);
    if (!Reaction.isRecording) return this._picture.tryGetValue(key);
    this._watch(key, "value").recordRead();
    return this._picture.tryGetValue(key);
  }

  /** @param {any} key @returns {any} */
  get(key) {
    const res = this.tryGetValue(key);
    if (!res.found) {
      throw new Error("The given key was not present in the dictionary.");
    }
    return res.value;
  }

  /** @param {any} key @param {any} value @returns {boolean} */
  set(key, value) {
    return this.setValue(key, value);
  }

  /**
   * Sets `key` to `value`, inserting or replacing the entry. Records no read.
   * @param {any} key
   * @param {any} value
   * @returns {boolean} True when the entry was added or its value changed.
   * @throws {TypeError} When fewer than two arguments are passed or `key` is `null`.
   */
  setValue(key, value) {
    if (arguments.length < 2) {
      throw new TypeError("Use setValue(key, value) to write a dictionary entry.");
    }
    return this.exchange(key, value).changed;
  }

  /**
   * Adds `key` or replaces its value, returning whether it changed and the old value.
   * @param {any} key
   * @param {any} value
   * @returns {{ changed: boolean, found: boolean, oldValue: any }}
   */
  exchange(key, value) {
    if (arguments.length < 2) {
      throw new TypeError("Use exchange(key, value) to write a dictionary entry.");
    }
    requireKey(key);
    const incoming = Object.freeze({ key, value });
    const res = treeAdd(this._picture._root, incoming, this._entryCompare, (existing, next) => {
      if (this._valueEquals(next.value, existing.value)) {
        return { replace: false, stored: existing };
      }
      return { replace: true, stored: Object.freeze({ key: existing.key, value: next.value }) };
    });
    if (!res.changed) {
      return { changed: false, found: true, oldValue: res.previous.value };
    }
    this._commitRoot(res.root);
    const change = res.inserted
      ? { kind: ChangeKind.added, key, value }
      : { kind: ChangeKind.updated, key: res.previous.key, value, previousValue: res.previous.value };
    this._notify([change]);
    return {
      changed: true,
      found: !res.inserted,
      oldValue: res.inserted ? undefined : res.previous.value,
    };
  }

  /**
   * Inserts `[key, value]` when `key` is not already present. Records no read.
   * @param {any} key
   * @param {any} value
   * @returns {boolean} True when the entry was added; false when `key` already existed.
   * @throws {TypeError} When `key` is `null`.
   */
  add(key, value) {
    requireKey(key);
    const res = treeAdd(this._picture._root, Object.freeze({ key, value }), this._entryCompare, null);
    if (!res.changed) return false;
    this._commitRoot(res.root);
    this._notify([{ kind: ChangeKind.added, key, value }]);
    return true;
  }

  /**
   * Removes `key` when present. Records no read.
   * @param {any} key
   * @returns {boolean} True when an entry was removed.
   * @throws {TypeError} When `key` is `null`.
   */
  remove(key) {
    requireKey(key);
    const res = treeRemove(this._picture._root, { key }, this._entryCompare);
    if (!res.removed) return false;
    this._commitRoot(res.root);
    this._notify([{ kind: ChangeKind.removed, key: res.removedItem.key, value: res.removedItem.value }]);
    return true;
  }

  /**
   * Removes every entry. Records no read. Wakes whole-dictionary readers and any
   * per-key watchers for removed keys. Does nothing when already empty.
   */
  clear() {
    if (this._picture._root === null) return;
    const net = [];
    for (const entry of treeIterate(this._picture._root)) {
      net.push({ kind: ChangeKind.removed, key: entry.key, value: entry.value });
    }
    this._commitRoot(null);
    this._notify(net);
  }

  /**
   * Applies a sequence of changes atomically.
   * @param {Iterable<{ kind: "added" | "removed" | "updated", key: any, value?: any }>} changes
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
      requireKey(ch.key);
      list.push(ch);
    }
    if (list.length === 0) return false;

    const oldRoot = this._picture._root;
    let root = oldRoot;
    for (const ch of list) {
      if (ch.kind === ChangeKind.removed) {
        const res = treeRemove(root, { key: ch.key }, this._entryCompare);
        if (!res.removed) {
          throw new ReactiveException("Apply cannot remove a key that is not in the dictionary.");
        }
        root = res.root;
      } else if (ch.kind === ChangeKind.added) {
        const res = treeAdd(root, Object.freeze({ key: ch.key, value: ch.value }), this._entryCompare, null);
        if (!res.changed) {
          throw new ReactiveException("Apply cannot add a key that is already in the dictionary.");
        }
        root = res.root;
      } else {
        const existing = treeFind(root, { key: ch.key }, this._entryCompare);
        if (!existing.found) {
          throw new ReactiveException("Apply cannot update a key that is not in the dictionary.");
        }
        const res = treeAdd(root, Object.freeze({ key: ch.key, value: ch.value }), this._entryCompare, (oldEntry, next) => {
          if (this._valueEquals(next.value, oldEntry.value)) {
            return { replace: false, stored: oldEntry };
          }
          return { replace: true, stored: Object.freeze({ key: oldEntry.key, value: next.value }) };
        });
        root = res.root;
      }
    }

    const net = [];
    treeDiff(
      oldRoot,
      root,
      this._entryCompare,
      (entry) => net.push({ kind: ChangeKind.added, key: entry.key, value: entry.value }),
      (entry) => net.push({ kind: ChangeKind.removed, key: entry.key, value: entry.value }),
      (older, newer) => {
        if (!this._valueEquals(newer.value, older.value)) {
          net.push({ kind: ChangeKind.updated, key: newer.key, value: newer.value, previousValue: older.value });
        }
      },
    );
    if (net.length === 0) return false;
    this._commitRoot(root);
    this._notify(net);
    return true;
  }

  /** Enumerates `[key, value]` pairs in comparer order. Subscribes to the whole dictionary. */
  [Symbol.iterator]() {
    return this.entries[Symbol.iterator]();
  }

  _commitRoot(root) {
    this._picture = root === null
      ? this._empty
      : new SortedDictionaryVersion(root, this._compare, this._valueEquals, this);
    this._value = this._picture;
  }

  _notify(net) {
    this.triggerReactions();
    for (const change of net) {
      const slot = this._findSlot(change.key);
      if (slot === null) continue;
      if (change.kind !== ChangeKind.updated && slot.presence !== null) {
        slot.presence.triggerReactions();
      }
      if (slot.value !== null) slot.value.triggerReactions();
    }
  }

  _watch(key, part) {
    const pos = this._locateSlot(key);
    let slot;
    if (pos.found) {
      slot = this._slots[pos.index];
    } else {
      slot = { sample: key, presence: null, value: null };
      this._slots.splice(pos.index, 0, slot);
    }
    if (slot[part] === null) slot[part] = new Signal();
    return slot[part];
  }

  _findSlot(key) {
    const pos = this._locateSlot(key);
    return pos.found ? this._slots[pos.index] : null;
  }

  _locateSlot(key) {
    let lo = 0;
    let hi = this._slots.length;
    while (lo < hi) {
      const mid = (lo + hi) >>> 1;
      const c = this._compare(key, this._slots[mid].sample);
      if (c === 0) return { found: true, index: mid };
      if (c < 0) hi = mid;
      else lo = mid + 1;
    }
    return { found: false, index: lo };
  }
}

function requireKey(key) {
  if (key === null) throw new TypeError("key must not be null");
}

function readEntry(entry) {
  if (Array.isArray(entry)) {
    if (entry.length < 2) throw new TypeError("a dictionary entry must be a [key, value] pair");
    return { key: entry[0], value: entry[1] };
  }
  if (entry != null && typeof entry === "object" && "key" in entry) {
    return { key: entry.key, value: entry.value };
  }
  throw new TypeError("a dictionary entry must be a [key, value] pair");
}

function normalizeConstruction(entries, options) {
  let source = entries;
  let bag = options;
  if (options === undefined && isOptionsObject(entries)) {
    source = undefined;
    bag = entries;
  }
  if (bag !== undefined) {
    if (bag === null || typeof bag !== "object" || Array.isArray(bag)) {
      throw new TypeError("ReactiveSortedDictionary options must be an object");
    }
  }
  let compare = defaultCompare;
  if (bag?.compare !== undefined && bag?.compare !== null) {
    if (typeof bag.compare !== "function") throw new TypeError("compare must be a function");
    compare = bag.compare;
  }
  let valueEquals = Object.is;
  if (bag?.valueEquals !== undefined && bag?.valueEquals !== null) {
    if (typeof bag.valueEquals !== "function") throw new TypeError("valueEquals must be a function");
    valueEquals = bag.valueEquals;
  }
  const registerOptions = bag?.name !== undefined ? { name: bag.name } : undefined;
  return { entries: source, compare, valueEquals, registerOptions };
}

function isOptionsObject(value) {
  if (value === null || typeof value !== "object") return false;
  if (typeof value[Symbol.iterator] === "function") return false;
  return true;
}
